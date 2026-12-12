using NAudio.CoreAudioApi;
using NAudio.Wave;
using Talkto.Core.Audio;

namespace Talkto.App.Services;

/// <summary>Records the microphone as 16 kHz mono 16-bit PCM (what the engine wants) and reports a live level.</summary>
internal sealed class AudioCapture : IDisposable
{
    private const int MaxBytes = WavWriter.SampleRate * 2 * 600; // 10 minutes
    private readonly object _gate = new();
    private MemoryStream _pcm = new();
    private WasapiRecorder? _rec;
    private CancellationTokenSource? _feed;

    /// <summary>0..1 peak of the latest buffer. Raised on the capture thread.</summary>
    public event Action<float>? Level;
    public bool IsRecording { get; private set; }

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
        if (IsRecording) return;
        lock (_gate) _pcm = new MemoryStream();

        // Test hook: feed a WAV in real time instead of the microphone (used by the end-to-end timing script).
        if (Environment.GetEnvironmentVariable("TALKTO_TEST_AUDIO") is { Length: > 0 } wav && File.Exists(wav))
        {
            StartFeed(wav); IsRecording = true; return;
        }

        using var en = new MMDeviceEnumerator();
        MMDevice dev;
        try { dev = !string.IsNullOrEmpty(deviceId) ? en.GetDevice(deviceId) : en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console); }
        catch (Exception) { dev = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console); } // chosen mic unplugged: fall back

        _rec = new WasapiRecorderBuilder().WithDevice(dev).WithFormat(new WaveFormat(WavWriter.SampleRate, 16, 1)).WithBufferLength(50).Build();
        _rec.DataAvailable += OnData;
        _rec.StartRecording();
        IsRecording = true;
        var f = _rec.WaveFormat;
        Log.Info($"audio: recording from '{dev.FriendlyName}' as {f.SampleRate} Hz, {f.Channels} ch, {f.BitsPerSample}-bit");
    }

    private void OnData(ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags, long devicePosition, long qpcPosition)
    {
        Append(buffer);
    }

    private void Append(ReadOnlySpan<byte> buffer)
    {
        lock (_gate) { if (_pcm.Length + buffer.Length <= MaxBytes) _pcm.Write(buffer); }
        Level?.Invoke(AudioLevel.Peak(buffer));
    }

    private void StartFeed(string wavPath)
    {
        var data = File.ReadAllBytes(wavPath).AsMemory(44);
        _feed = new CancellationTokenSource();
        var ct = _feed.Token;
        _ = Task.Run(async () =>
        {
            const int chunk = WavWriter.SampleRate * 2 / 50; // 20 ms
            for (int i = 0; i < data.Length && !ct.IsCancellationRequested; i += chunk)
            {
                Append(data.Span.Slice(i, Math.Min(chunk, data.Length - i)));
                try { await Task.Delay(20, ct); } catch (OperationCanceledException) { break; }
            }
        });
    }

    /// <summary>Stops recording and returns everything captured as raw PCM16.</summary>
    public byte[] Stop()
    {
        IsRecording = false;
        _feed?.Cancel(); _feed = null;
        if (_rec is { } r)
        {
            _rec = null;
            try { r.StopRecording(); } catch (Exception e) { Log.Info("audio: stop failed: " + e.Message); }
            r.DataAvailable -= OnData;
            r.Dispose();
        }
        lock (_gate) return _pcm.ToArray();
    }

    public void Dispose() => Stop();
}
