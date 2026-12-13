using System.Diagnostics;
using System.Threading.Channels;
using Talkto.Core.Audio;
using Talkto.Core.Cleanup;
using Talkto.Core.Engine;
using Talkto.Core.Hotkeys;
using Talkto.Core.Settings;
using Talkto.Core.Storage;
using Talkto.Core.Text;

namespace Talkto.App.Services;

/// <summary>Where a finished dictation goes: pasted into the focused app (the default), or into talkto's own notes.</summary>
internal enum DictationTarget { Paste, NewNote, EditorAppend }

/// <summary>What a finished dictation is, for the notes side.</summary>
internal sealed record DictationResult(string Text, string EnrichText, string? Tone, string? AudioPath, int DurationMs, long HistoryId);

internal enum PillState { Idle, Listening, HandsFree, Transcribing, Done, Error, NoModel, Paused }

/// <summary>
/// The dictation pipeline: hotkey down -> record; hotkey up -> transcribe -> word list -> optional AI cleanup
/// -> save -> paste. Hotkey events are serialized through a channel (only the loop thread touches the microphone);
/// transcription runs off that loop so a new recording can start while the previous text is still being processed.
/// Pastes stay in order and never happen while the user is holding the hotkey for the next recording.
/// Rule: once the engine returned text, that text is saved even if a later step fails.
/// </summary>
internal sealed class DictationController : IDisposable
{
    private const int MinClipMs = 300;        // shorter than this is an accidental tap
    private const float SilencePeak = 0.01f;  // whole clip quieter than this: the mic heard nothing

    private readonly HotkeyHook _hook;
    private readonly AudioCapture _audio;
    private readonly EngineHost _engine;
    private readonly ModelManager _models;
    private readonly Paster _paster;
    private readonly DictationStore _store;
    private readonly Func<AppSettings> _settings;
    private readonly Lazy<AiCleanupClient> _ai = new(() => new AiCleanupClient(new HttpClient())); // off by default: don't build it until used
    private static readonly byte[] SilentWav = WavWriter.ToWavBytes(new byte[WavWriter.BytesPerSecond * 3 / 10]); // warm-up clip, 0.3 s
    private readonly record struct Evt(HotkeyAction Action, DictationTarget Target = DictationTarget.Paste);
    private readonly Channel<Evt> _events = Channel.CreateUnbounded<Evt>();
    private readonly SemaphoreSlim _pipeline = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private DateTime _lastEngineUseUtc = DateTime.MinValue;
    private DateTime _recordStartUtc;
    private volatile bool _listening;
    private string? _micNote;
    private int _generation;

    /// <summary>Raised on any thread; the UI marshals to its dispatcher.</summary>
    public event Action<PillState, string?>? StateChanged;
    public event Action? HistoryChanged;

    public volatile bool Paused;

    /// <summary>Where the recording that is running (or ran last) will go. Hotkey recordings are always <see cref="DictationTarget.Paste"/>.</summary>
    public volatile DictationTarget CurrentTarget;

    /// <summary>
    /// Offers the finished text to the app itself before pasting. Return true if it was taken (saved as a note); false to paste as usual.
    /// Called on a background thread; the host marshals to the UI.
    /// </summary>
    public Func<DictationTarget, DictationResult, Task<bool>>? Deliver { get; set; }

    /// <summary>Raised after the engine returned text, with the dominant tone it sensed (null if none). Any thread.</summary>
    public event Action<string?>? Transcribed;

    /// <summary>The record button in the app: same pipeline as the hotkey, but the text goes to a note.</summary>
    public void StartManual(DictationTarget target) => _events.Writer.TryWrite(new Evt(HotkeyAction.Start, target));
    public void StopManual() => _events.Writer.TryWrite(new Evt(HotkeyAction.Stop));
    public bool IsListening => _listening;

    public DictationController(HotkeyHook hook, AudioCapture audio, EngineHost engine, ModelManager models, Paster paster, DictationStore store, Func<AppSettings> settings)
    {
        (_hook, _audio, _engine, _models, _paster, _store, _settings) = (hook, audio, engine, models, paster, store, settings);
        _hook.Action += a => _events.Writer.TryWrite(new Evt(a));   // never block the keyboard hook
        // Hitting the recording limit or losing the mic: stop and process what was captured so far.
        _audio.LimitReached += () => { _micNote = "Recording limit reached"; _events.Writer.TryWrite(new Evt(HotkeyAction.Stop)); };
        _audio.DeviceLost += why => { _micNote = "Mic disconnected"; Log.Info("audio: " + why); _events.Writer.TryWrite(new Evt(HotkeyAction.Stop)); };
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await foreach (var ev in _events.Reader.ReadAllAsync(_cts.Token))
                {
                    try
                    {
                        switch (ev.Action)
                        {
                            case HotkeyAction.Start: OnStart(false, ev.Target); break;
                            case HotkeyAction.StartHandsFree: OnStart(true, DictationTarget.Paste); break;
                            case HotkeyAction.Stop: OnStop(); break;
                            case HotkeyAction.Cancel: OnCancel(); break;
                        }
                    }
                    catch (Exception e) { RecoverFromLoopError(e); }
                }
                return; // channel completed (shutting down)
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { Log.Info("dictation: input loop failed, restarting it: " + e); }
        }
    }

    private void RecoverFromLoopError(Exception e)
    {
        Log.Info("dictation: " + e);
        _listening = false;
        try { _audio.Stop(); } catch (Exception e2) { Log.Info("audio: " + e2.Message); }
        Emit(PillState.Error, "Recording failed: " + e.Message);
    }

    private void OnStart(bool handsFree, DictationTarget target)
    {
        if (Paused || _hook.Recording || _listening) { if (handsFree) _hook.EndHandsFree(); return; }
        if (!ModelReady())
        {   // fail before recording: speaking for ten seconds and then being told there is no model would be worse
            if (handsFree) _hook.EndHandsFree();
            return;
        }
        CurrentTarget = target;
        _listening = true;
        _micNote = null;
        _recordStartUtc = DateTime.UtcNow;
        Interlocked.Increment(ref _generation);
        _audio.Start(_settings().MicDeviceId);
        Emit(handsFree ? PillState.HandsFree : PillState.Listening, null);
        Log.Info(handsFree ? "dictation: listening (hands-free)" : "dictation: listening");
        if (DateTime.UtcNow - _lastEngineUseUtc > TimeSpan.FromMinutes(4)) _ = WarmUpAsync(); // load the model while the user speaks
    }

    /// <summary>True if the chosen model is downloaded. If not, shows a capsule that opens the Models page.</summary>
    private bool ModelReady()
    {
        var id = EngineModels.FromChoice(_settings().Model);
        if (!_models.IsInstalled(id))
        {   // the cached answer may be old (a download just finished elsewhere): ask the engine once before refusing
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { _models.RefreshAsync(limit.Token).Wait(); } catch (AggregateException) { }   // a hung `multimodal list` is killed after 3 s
        }
        if (_models.IsInstalled(id)) return true;
        Emit(PillState.NoModel, _models.AnyInstalled ? $"{EngineModels.DisplayName(id)} isn't downloaded. Click to choose a model." : "No speech model yet. Click to download one.");
        return false;
    }

    private void OnCancel()
    {
        _hook.EndHandsFree();
        if (!_listening) return;
        _listening = false; _audio.Stop();
        Log.Info("dictation: cancelled (another key was pressed, or paused)");
        Emit(Paused ? PillState.Paused : PillState.Idle, null);
    }

    private void OnStop()
    {
        _hook.EndHandsFree(); // however the recording ended (key, capsule click, limit, lost mic), latched mode ends with it
        if (!_listening) return;
        _listening = false;
        var pcm = _audio.Stop();
        var note = _micNote; _micNote = null;
        var stopped = Stopwatch.StartNew();
        int ms = WavWriter.DurationMs(pcm.Length);
        if (ms < MinClipMs) { Log.Info($"dictation: ignored a {ms} ms tap"); Emit(PillState.Idle, null); return; }
        // Build the WAV now so the raw PCM is not kept alive by the background task.
        var wav = WavWriter.ToWavBytes(pcm);
        var silent = AudioLevel.Peak(pcm) < SilencePeak;
        Emit(PillState.Transcribing, null);
        var gen = _generation;
        var target = CurrentTarget;
        _ = Task.Run(() => ProcessAsync(wav, silent, ms, _recordStartUtc, stopped, gen, note, target));
    }

    private async Task WarmUpAsync()
    {
        try
        {
            var client = await _engine.EnsureStartedAsync(_cts.Token);
            _lastEngineUseUtc = DateTime.UtcNow; // don't start a second warm-up while this one loads the model
            await client.TranscribeAsync(SilentWav, EngineModels.FromChoice(_settings().Model), 0.3, _cts.Token, _settings().Language);
            Log.Info("dictation: model warmed up");
        }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Info("dictation: warm-up failed: " + e.Message); }
    }

    private async Task ProcessAsync(byte[] wav, bool silent, int durationMs, DateTime startedUtc, Stopwatch sinceStop, int generation, string? micNote, DictationTarget target)
    {
        try
        {
            await _pipeline.WaitAsync(_cts.Token).ConfigureAwait(false);
            try { await RunPipelineAsync(wav, silent, durationMs, startedUtc, sinceStop, generation, micNote, target).ConfigureAwait(false); }
            finally { _pipeline.Release(); }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) // last resort: the spinner must never stay up with no explanation
        {
            Log.Info("dictation: unexpected failure: " + e);
            Emit(PillState.Error, "Dictation failed: " + e.Message, generation);
        }
    }

    private async Task RunPipelineAsync(byte[] wav, bool silent, int durationMs, DateTime startedUtc, Stopwatch sinceStop, int generation, string? micNote, DictationTarget target)
    {
        var settings = _settings();
        if (silent)
        {
            Log.Info("dictation: clip was silent");
            Emit(PillState.Error, "Didn't hear anything. Check your microphone.", generation);
            return;
        }

        var audioTask = SaveAudioAsync(startedUtc, wav); // runs alongside transcription instead of delaying it

        var model = EngineModels.FromChoice(settings.Model);
        TranscriptionResult result; long engineMs;
        try
        {
            var client = await _engine.EnsureStartedAsync(_cts.Token).ConfigureAwait(false);
            var sw = Stopwatch.StartNew();
            result = await client.TranscribeAsync(wav, model, durationMs / 1000.0, _cts.Token, settings.Language).ConfigureAwait(false);
            engineMs = sw.ElapsedMilliseconds;
            _lastEngineUseUtc = DateTime.UtcNow;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info("dictation: engine failed: " + e.Message);
            Save(startedUtc, durationMs, "", "", [], model, await audioTask.ConfigureAwait(false), (int)sinceStop.ElapsedMilliseconds, "failed", e.Message);
            Emit(PillState.Error, e is EngineException ? e.Message : "Something went wrong: " + e.Message, generation);
            return;
        }

        // From here on we have real text. Nothing below may discard it.
        var finalText = result.Text.Trim();
        try { finalText = WordList.Apply(finalText, _store.GetWords()); }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Info("dictation: word list skipped: " + e.Message); }

        long aiMs = 0; string? aiNote = null;
        if (settings.AiCleanup.Enabled && finalText.Length > 0)
        {
            var sw = Stopwatch.StartNew();
            var ai = await _ai.Value.CleanAsync(new AiCleanupOptions(settings.AiCleanup.BaseUrl, settings.AiCleanup.Model,
                SecretStore.Unprotect(settings.AiCleanup.ApiKeyProtected), settings.AiCleanup.Prompt, TimeSpan.FromSeconds(10)),
                finalText, _cts.Token).ConfigureAwait(false);
            aiMs = sw.ElapsedMilliseconds;
            if (ai.Error != null) { Log.Info("dictation: " + ai.Error); aiNote = "Pasted without AI cleanup"; }
            finalText = ai.Text;
        }

        if (finalText.Length == 0)
        {
            Save(startedUtc, durationMs, result.EnrichText, "", result.Tags, model, await audioTask.ConfigureAwait(false), (int)sinceStop.ElapsedMilliseconds, "empty", null);
            Emit(PillState.Error, "No speech detected.", generation);
            return;
        }

        // Saved before pasting: if the paste fails the text is still in the history.
        var audioPath = await audioTask.ConfigureAwait(false);
        var id = Save(startedUtc, durationMs, result.EnrichText, finalText, result.Tags, model, audioPath, (int)sinceStop.ElapsedMilliseconds, "ok", null);

        var tone = AnnotatedTranscript.Parse(result.EnrichText).DominantTone;
        Transcribed?.Invoke(tone);

        // The app's own notes get first refusal: a voice note, or text for the editor that is open.
        if (Deliver is { } deliver)
        {
            bool taken;
            try { taken = await deliver(target, new DictationResult(finalText, result.EnrichText, tone, audioPath, durationMs, id)).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException) { Log.Info("dictation: could not hand the text to the notes, pasting instead: " + e.Message); taken = false; }
            if (taken)
            {
                Emit(PillState.Done, "Saved as a note", generation);
                Log.Info($"dictation: #{id} audio {durationMs} ms | engine {engineMs} ms | ai {aiMs} ms | to notes {sinceStop.ElapsedMilliseconds} ms after release");
                return;
            }
        }

        // Never paste while the user is holding the hotkey for the next recording (it would arrive as Win+Ctrl+V).
        while (_listening) await Task.Delay(50, _cts.Token).ConfigureAwait(false);

        long releaseToPaste = -1;
        try
        {   // "Done" is shown the moment Ctrl+V is sent; the clipboard restore that follows runs in the background of the pill
            await _paster.PasteAsync(finalText, () => { releaseToPaste = sinceStop.ElapsedMilliseconds; Emit(PillState.Done, micNote != null ? "Pasted. " + micNote : aiNote ?? PastePreview.Of(finalText), generation); }, _cts.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info("dictation: paste failed: " + e.Message);
            Emit(PillState.Error, id != 0 ? "Couldn't paste. Text is in History." : "Couldn't paste or save the text.", generation);
            return;
        }
        Log.Info($"dictation: #{id} audio {durationMs} ms | engine {engineMs} ms | ai {aiMs} ms | release-to-paste {releaseToPaste} ms");
    }

    /// <summary>Keeps the recording next to the history entry. Returns null if it can't be saved: the recording is a bonus and must never lose the dictation.</summary>
    private async Task<string?> SaveAudioAsync(DateTime startedUtc, byte[] wav)
    {
        var local = startedUtc.ToLocalTime();
        var path = Path.Combine(Paths.AudioDir, local.ToString("yyyy"), local.ToString("MM"), local.ToString("yyyyMMdd-HHmmss-fff") + ".wav");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, wav, _cts.Token).ConfigureAwait(false);
            return path;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Info("dictation: could not save audio: " + e.Message);
            return null;
        }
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

    /// <summary>Stops a hands-free recording and pastes it (the capsule was clicked). Goes through the same channel as the keys.</summary>
    public void StopHandsFree() => _events.Writer.TryWrite(new Evt(HotkeyAction.Stop));

    /// <summary>Pausing goes through the same channel as the hotkey so only the loop thread touches the microphone.</summary>
    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (paused) _events.Writer.TryWrite(new Evt(HotkeyAction.Cancel));
        Emit(paused ? PillState.Paused : PillState.Idle, null);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _events.Writer.TryComplete();
        try { _audio.Dispose(); } catch (Exception e) { Log.Info("audio: " + e.Message); }
    }
}
