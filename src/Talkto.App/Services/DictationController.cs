using System.Diagnostics;
using System.Net.Http;
using System.Threading.Channels;
using Talkto.Core.Audio;
using Talkto.Core.Cleanup;
using Talkto.Core.Engine;
using Talkto.Core.Hotkeys;
using Talkto.Core.Settings;
using Talkto.Core.Storage;
using Talkto.Core.Text;

namespace Talkto.App.Services;

internal enum PillState { Idle, Listening, Transcribing, Done, Error, Paused }

/// <summary>
/// The dictation pipeline: hotkey down -> record; hotkey up -> transcribe -> word list -> optional AI cleanup
/// -> save -> paste. Hotkey events are serialized through a channel; transcription runs off that loop so a new
/// recording can start while the previous text is still being processed (pastes stay in order).
/// </summary>
internal sealed class DictationController : IDisposable
{
    private const int MinClipMs = 300;        // shorter than this is an accidental tap
    private const float SilencePeak = 0.01f;  // whole clip quieter than this: the mic heard nothing

    private readonly HotkeyHook _hook;
    private readonly AudioCapture _audio;
    private readonly EngineHost _engine;
    private readonly Paster _paster;
    private readonly DictationStore _store;
    private readonly Func<AppSettings> _settings;
    private readonly AiCleanupClient _ai = new(new HttpClient());
    private readonly Channel<HotkeyAction> _events = Channel.CreateUnbounded<HotkeyAction>();
    private readonly SemaphoreSlim _pipeline = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private DateTime _lastEngineUseUtc = DateTime.MinValue;
    private DateTime _recordStartUtc;
    private volatile bool _listening;
    private int _generation;

    /// <summary>Raised on any thread; the UI marshals to its dispatcher.</summary>
    public event Action<PillState, string?>? StateChanged;
    public event Action<float>? Level;
    public event Action? HistoryChanged;

    public volatile bool Paused;

    public DictationController(HotkeyHook hook, AudioCapture audio, EngineHost engine, Paster paster, DictationStore store, Func<AppSettings> settings)
    {
        (_hook, _audio, _engine, _paster, _store, _settings) = (hook, audio, engine, paster, store, settings);
        _hook.Action += a => _events.Writer.TryWrite(a);   // never block the keyboard hook
        _audio.Level += l => Level?.Invoke(l);
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        try
        {
            await foreach (var a in _events.Reader.ReadAllAsync(_cts.Token))
            {
                try
                {
                    switch (a)
                    {
                        case HotkeyAction.Start: OnStart(); break;
                        case HotkeyAction.Stop: OnStop(); break;
                        case HotkeyAction.Cancel: OnCancel(); break;
                    }
                }
                catch (Exception e)
                {
                    Log.Info("dictation: " + e);
                    _listening = false; _audio.Stop();
                    Emit(PillState.Error, "Microphone problem: " + e.Message);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void OnStart()
    {
        if (Paused || _hook.Recording || _listening) return;
        _listening = true;
        _recordStartUtc = DateTime.UtcNow;
        Interlocked.Increment(ref _generation);
        _audio.Start(_settings().MicDeviceId);
        Emit(PillState.Listening, null);
        Log.Info("dictation: listening");
        if (DateTime.UtcNow - _lastEngineUseUtc > TimeSpan.FromMinutes(4)) _ = WarmUpAsync(); // load the model while the user speaks
    }

    private void OnCancel()
    {
        if (!_listening) return;
        _listening = false; _audio.Stop();
        Log.Info("dictation: cancelled (another key was pressed)");
        Emit(Paused ? PillState.Paused : PillState.Idle, null);
    }

    private void OnStop()
    {
        if (!_listening) return;
        _listening = false;
        var pcm = _audio.Stop();
        var stopped = Stopwatch.StartNew();
        int ms = WavWriter.DurationMs(pcm.Length);
        if (ms < MinClipMs) { Log.Info($"dictation: ignored a {ms} ms tap"); Emit(PillState.Idle, null); return; }
        Emit(PillState.Transcribing, null);
        var gen = _generation;
        _ = Task.Run(() => ProcessAsync(pcm, ms, _recordStartUtc, stopped, gen));
    }

    private async Task WarmUpAsync()
    {
        try
        {
            var client = await _engine.EnsureStartedAsync(_cts.Token);
            _lastEngineUseUtc = DateTime.UtcNow; // don't start a second warm-up while this one loads the model
            await client.TranscribeAsync(WavWriter.ToWavBytes(new byte[WavWriter.SampleRate * 2 * 3 / 10]), EngineModels.FromChoice(_settings().Model), 0.3, _cts.Token);
            Log.Info("dictation: model warmed up");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Info("dictation: warm-up failed: " + e.Message); }
    }

    private async Task ProcessAsync(byte[] pcm, int durationMs, DateTime startedUtc, Stopwatch sinceStop, int generation)
    {
        await _pipeline.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var settings = _settings();
            if (AudioLevel.Peak(pcm) < SilencePeak)
            {
                Log.Info("dictation: clip was silent");
                Emit(PillState.Error, "Didn't hear anything. Check your microphone.", generation);
                return;
            }

            var wav = WavWriter.ToWavBytes(pcm);
            var audioPath = Path.Combine(Paths.AudioDir, startedUtc.ToLocalTime().ToString("yyyy"), startedUtc.ToLocalTime().ToString("MM"),
                startedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss-fff") + ".wav");
            try { Directory.CreateDirectory(Path.GetDirectoryName(audioPath)!); await File.WriteAllBytesAsync(audioPath, wav); }
            catch (IOException e) { Log.Info("dictation: could not save audio: " + e.Message); audioPath = null!; }

            var model = EngineModels.FromChoice(settings.Model);
            string rawText = "", finalText = ""; IReadOnlyList<string> tags = [];
            long engineMs = 0, aiMs = 0;
            try
            {
                var client = await _engine.EnsureStartedAsync(_cts.Token).ConfigureAwait(false);
                var sw = Stopwatch.StartNew();
                var result = await client.TranscribeAsync(wav, model, durationMs / 1000.0, _cts.Token).ConfigureAwait(false);
                engineMs = sw.ElapsedMilliseconds;
                _lastEngineUseUtc = DateTime.UtcNow;

                rawText = result.EnrichText; tags = result.Tags;
                finalText = WordList.Apply(result.Text.Trim(), _store.GetWords());

                if (settings.AiCleanup.Enabled && finalText.Length > 0)
                {
                    sw.Restart();
                    var ai = await _ai.CleanAsync(new AiCleanupOptions(settings.AiCleanup.BaseUrl, settings.AiCleanup.Model,
                        SecretStore.Unprotect(settings.AiCleanup.ApiKeyProtected), settings.AiCleanup.Prompt, TimeSpan.FromSeconds(10)),
                        finalText, _cts.Token).ConfigureAwait(false);
                    aiMs = sw.ElapsedMilliseconds;
                    if (ai.Error != null) Log.Info("dictation: " + ai.Error);
                    finalText = ai.Text;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Info("dictation: failed: " + e.Message);
                Save(startedUtc, durationMs, "", "", [], model, audioPath, (int)sinceStop.ElapsedMilliseconds, "failed", e.Message);
                Emit(PillState.Error, e is EngineException ? e.Message : "Something went wrong: " + e.Message, generation);
                return;
            }

            if (finalText.Length == 0)
            {
                Save(startedUtc, durationMs, rawText, "", tags, model, audioPath, (int)sinceStop.ElapsedMilliseconds, "empty", null);
                Emit(PillState.Error, "No speech detected.", generation);
                return;
            }

            // Saved before pasting: if the paste fails the text is still in the history.
            var id = Save(startedUtc, durationMs, rawText, finalText, tags, model, audioPath, (int)sinceStop.ElapsedMilliseconds, "ok", null);
            long releaseToPaste = -1;
            try { await _paster.PasteAsync(finalText, () => releaseToPaste = sinceStop.ElapsedMilliseconds, _cts.Token).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Info("dictation: paste failed: " + e.Message);
                Emit(PillState.Error, "Couldn't paste. The text is in your history.", generation);
                return;
            }
            Log.Info($"dictation: #{id} audio {durationMs} ms | engine {engineMs} ms | ai {aiMs} ms | release-to-paste {releaseToPaste} ms");
            Emit(PillState.Done, null, generation);
        }
        catch (OperationCanceledException) { }
        finally { _pipeline.Release(); }
    }

    private long Save(DateTime startedUtc, int durationMs, string raw, string text, IReadOnlyList<string> tags, string model, string? audioPath, int latencyMs, string status, string? error)
    {
        try
        {
            var id = _store.Insert(new DictationRecord(0, startedUtc, durationMs, raw, text, tags, model, audioPath, latencyMs, status, error));
            HistoryChanged?.Invoke();
            return id;
        }
        catch (Exception e) { Log.Info("dictation: could not save to history: " + e.Message); return 0; }
    }

    /// <summary>Results of a finished pipeline are only shown if the user hasn't started a newer recording since.</summary>
    private void Emit(PillState state, string? message, int? generation = null)
    {
        if (generation is { } g && (g != Volatile.Read(ref _generation) || _listening)) return;
        StateChanged?.Invoke(state == PillState.Idle && Paused ? PillState.Paused : state, message);
    }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused && _listening) { _listening = false; _audio.Stop(); }
        Emit(paused ? PillState.Paused : PillState.Idle, null);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _events.Writer.TryComplete();
        _audio.Dispose();
    }
}
