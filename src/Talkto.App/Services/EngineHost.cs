using System.Diagnostics;
using System.Net.Http;
using Talkto.Core.Engine;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.JobObjects;

namespace Talkto.App.Services;

/// <summary>
/// Runs the local speech engine (multimodal.exe serve) on 127.0.0.1 and keeps it tied to this app's lifetime.
/// The engine itself loads the model on the first request and unloads it after the keep-alive (5 min idle).
/// </summary>
internal sealed class EngineHost : IDisposable
{
    public const int Port = 47821;
    public static string BaseUrl => $"http://127.0.0.1:{Port}";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly EngineClient _health;
    private Process? _proc;
    private HANDLE _job;
    private bool _disposed;

    public EngineHost() => _health = new EngineClient(_http, BaseUrl);

    public bool ProcessRunning => _proc is { HasExited: false };

    /// <summary>Starts the engine if needed and waits until it answers /health. Throws EngineException on failure.</summary>
    public async Task EnsureStartedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await _health.IsHealthyAsync(ct).ConfigureAwait(false)) return; // ours, or a survivor of a previous run

            var bin = Paths.EngineBin() ?? throw new EngineException("The speech engine was not found. Run scripts\\engine-setup.ps1 or reinstall talkto.");
            Log.Info($"engine: starting from {bin}");

            var psi = new ProcessStartInfo(Path.Combine(bin, "multimodal.exe"),
                $"serve --host 127.0.0.1 --port {Port} --keep-alive 5m --models {EngineModels.Small},{EngineModels.Medium}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            psi.Environment["MULTIMODAL_RUNNER_DIR"] = bin;

            _proc = Process.Start(psi) ?? throw new EngineException("Could not start the speech engine.");
            _proc.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Log.Info("engine: " + e.Data); };
            _proc.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Log.Info("engine!: " + e.Data); };
            _proc.BeginOutputReadLine(); _proc.BeginErrorReadLine();
            BindToLifetime(_proc);

            for (int i = 0; i < 100; i++)
            {
                if (_proc.HasExited) throw new EngineException($"The speech engine exited immediately (code {_proc.ExitCode}). See the log.");
                if (await _health.IsHealthyAsync(ct).ConfigureAwait(false)) { Log.Info("engine: ready"); return; }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            throw new EngineException("The speech engine did not become ready in 10 s.");
        }
        finally { _gate.Release(); }
    }

    /// <summary>Kill-on-close job: if talkto dies or is killed, the engine and its model runner die with it.</summary>
    private unsafe void BindToLifetime(Process p)
    {
        try
        {
            if (_job.IsNull) _job = PInvoke.CreateJobObject(null, default(Windows.Win32.Foundation.PCWSTR));
            if (_job.IsNull) return;
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = default;
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            PInvoke.SetInformationJobObject(_job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
            PInvoke.AssignProcessToJobObject(_job, new HANDLE(p.Handle));
        }
        catch (Exception e) { Log.Info("engine: job object failed: " + e.Message); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch (Exception) { }
        if (!_job.IsNull) PInvoke.CloseHandle(_job);
        _http.Dispose();
    }
}
