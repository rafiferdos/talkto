using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Talkto.Core.Audio;

namespace Talkto.App.Services;

/// <summary>Records the microphone as 16 kHz mono 16-bit PCM (what the engine wants) and reports a live level.</summary>
internal sealed class AudioCapture : IDisposable
{
    private const int MaxBytes = WavWriter.BytesPerSecond * 600; // 10 minutes
    private readonly object _gate = new();      // guards _pcm
    private readonly object _control = new();   // serialises Start/Stop (pause and shutdown can come from other threads)
    private MemoryStream _pcm = new();
    private WasapiRecorder? _rec;
    private CancellationTokenSource? _feed;
    private bool _limitRaised;

    /// <summary>0..1 peak of the latest buffer. Raised on the capture thread.</summary>
    public event Action<float>? Level;
    /// <summary>The 10-minute recording limit was reached; the audio so far is kept.</summary>
    public event Action? LimitReached;
    /// <summary>The microphone stopped delivering audio mid-recording (unplugged, device error).</summary>
    public event Action<string>? DeviceLost;
    private bool IsRecording { get; set; }

    public static IReadOnlyList<(string Id, string Name)> ListMics()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            var list = new List<(string, string)>();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) list.Add((d.ID, d.FriendlyName));
            return list;
        }
        catch (Exception e) { Log.Info("audio: could not list microphones: " + e.Message); return []; }
    }

    public void Start(string? deviceId)
    {
        lock (_control)
        {
            if (IsRecording) return;
            lock (_gate) { _pcm = new MemoryStream(); _limitRaised = false; }

            // Test hook: feed a WAV in real time instead of the microphone (used by the end-to-end timing script).
            if (Environment.GetEnvironmentVariable("TALKTO_TEST_AUDIO") is { Length: > 0 } wav && File.Exists(wav))
            {
                StartFeed(wav); IsRecording = true; return;
            }

            using var en = new MMDeviceEnumerator();
            MMDevice dev;
            try { dev = !string.IsNullOrEmpty(deviceId) ? en.GetDevice(deviceId) : en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console); }
            catch (Exception e)
            {   // the chosen mic is unplugged: fall back to the default one
                Log.Info("audio: chosen microphone unavailable, using the default: " + e.Message);
                dev = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            }

            var rec = new WasapiRecorderBuilder().WithDevice(dev).WithFormat(new WaveFormat(WavWriter.SampleRate, 16, 1)).WithBufferLength(50).Build();
            rec.DataAvailable += OnData;
            rec.RecordingStopped += OnRecorderStopped;
            try { rec.StartRecording(); }
            catch { rec.Dispose(); throw; }
            _rec = rec;
            IsRecording = true;
            var f = rec.WaveFormat;
            Log.Info($"audio: recording from '{dev.FriendlyName}' as {f.SampleRate} Hz, {f.Channels} ch, {f.BitsPerSample}-bit");
        }
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition) => Append(buffer);

    private void OnRecorderStopped(object? sender, StoppedEventArgs e)
    {
        // Only a stop we did not ask for (IsRecording still true) means the device went away.
        if (IsRecording) DeviceLost?.Invoke(e.Exception?.Message ?? "the recording stopped unexpectedly");
    }

    private void Append(ReadOnlySpan<byte> buffer)
    {
        bool limit = false;
        lock (_gate)
        {
            if (_pcm.Length + buffer.Length <= MaxBytes) _pcm.Write(buffer);
            else if (!_limitRaised) { _limitRaised = true; limit = true; }
        }
        if (limit) LimitReached?.Invoke();
        Level?.Invoke(AudioLevel.Peak(buffer));
    }

    private void StartFeed(string wavPath)
    {
        var data = File.ReadAllBytes(wavPath).AsMemory(WavWriter.HeaderSize);
        _feed = new CancellationTokenSource();
        var ct = _feed.Token;
        _ = Task.Run(async () =>
        {
            // Paced by a stopwatch, not by Task.Delay(20): Windows timers tick every ~15.6 ms, which would run the feed slower than real time.
            var clock = Stopwatch.StartNew();
            int fed = 0;
            while (fed < data.Length && !ct.IsCancellationRequested)
            {
                int due = (int)Math.Min(data.Length, clock.Elapsed.TotalSeconds * WavWriter.BytesPerSecond) & ~1; // whole samples
                if (due > fed) { Append(data.Span[fed..due]); fed = due; }
                try { await Task.Delay(10, ct); } catch (OperationCanceledException) { break; }
            }
        });
    }

    /// <summary>Stops recording and returns everything captured as raw PCM16. Always returns what was captured, even if the device misbehaves.</summary>
    public byte[] Stop()
    {
        lock (_control)
        {
            IsRecording = false;
            _feed?.Cancel(); _feed = null;
            if (_rec is { } r)
            {
                _rec = null;
                try { r.StopRecording(); } catch (Exception e) { Log.Info("audio: stop failed: " + e.Message); }
                try { r.DataAvailable -= OnData; r.RecordingStopped -= OnRecorderStopped; r.Dispose(); }
                catch (Exception e) { Log.Info("audio: dispose failed: " + e.Message); }
            }
            lock (_gate)
            {
                var data = _pcm.ToArray();
                _pcm = new MemoryStream(0); // don't keep the finished recording (and its spare capacity) alive while idle
                return data;
            }
        }
    }

    public void Dispose() => Stop();
}
