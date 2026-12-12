using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Talkto.Core.Engine;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.JobObjects;

namespace Talkto.App.Services;

/// <summary>
/// Runs the local speech engine (multimodal.exe serve) on 127.0.0.1 and keeps it tied to this app's lifetime.
/// The engine itself loads the model on the first request and unloads it after the keep-alive (5 min idle).
/// It listens on a random free port chosen at each launch, and the app only ever talks to the process it
/// started itself, so another local program cannot stand in for the engine.
/// </summary>
internal sealed class EngineHost : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _proc;
    private HANDLE _job;
    private bool _disposed;

    /// <summary>Valid after <see cref="EnsureStartedAsync"/> succeeded.</summary>
    private EngineClient? Client { get; set; }
    private bool ProcessRunning => _proc is { HasExited: false };

    /// <summary>Starts the engine if needed and waits until it answers /health. Throws EngineException on failure.</summary>
    public async Task<EngineClient> EnsureStartedAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ProcessRunning && Client is { } running && await running.IsHealthyAsync(ct).ConfigureAwait(false)) return running;

            StopProcess(); // exited, hung or never started: start a fresh one on a new port
            var bin = Paths.EngineBin() ?? throw new EngineException("The speech engine was not found. Run scripts\\engine-setup.ps1 or reinstall talkto.");
            int port = FreePort();
            Log.Info($"engine: starting from {bin} on port {port}");

            var psi = new ProcessStartInfo(Path.Combine(bin, "multimodal.exe"),
                $"serve --host 127.0.0.1 --port {port} --keep-alive 5m --models {string.Join(',', ModelCatalog.All.Where(ModelCatalog.IsSupported).Select(m => m.Id))}")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            psi.Environment["MULTIMODAL_RUNNER_DIR"] = bin;

            var proc = Process.Start(psi) ?? throw new EngineException("Could not start the speech engine.");
            _proc = proc;
            proc.OutputDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Log.Info("engine: " + e.Data); };
            proc.ErrorDataReceived += (_, e) => { if (e.Data is { Length: > 0 }) Log.Info("engine!: " + e.Data); };
            proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
            BindToLifetime(proc);

            var client = new EngineClient(_http, $"http://127.0.0.1:{port}");
            for (int i = 0; i < 100; i++)
            {
                if (proc.HasExited) throw new EngineException($"The speech engine exited immediately (code {proc.ExitCode}). See the log.");
                if (await client.IsHealthyAsync(ct).ConfigureAwait(false)) { Client = client; Log.Info("engine: ready"); return client; }
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            throw new EngineException("The speech engine did not become ready in 10 s.");
        }
        finally { _gate.Release(); }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; } finally { l.Stop(); }
    }

    /// <summary>Kill-on-close job: if talkto dies or is killed, the engine and its model runner die with it.</summary>
    internal unsafe void BindToLifetime(Process p)
    {
        try
        {
            if (_job.IsNull) _job = PInvoke.CreateJobObject(null, default(PCWSTR));
            if (_job.IsNull) return;
            JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = default;
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!PInvoke.SetInformationJobObject(_job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &info, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))
                || !PInvoke.AssignProcessToJobObject(_job, new HANDLE(p.Handle)))
                Log.Info("engine: could not bind to the kill-on-close job; it may outlive talkto if talkto is killed");
        }
        catch (Exception e) { Log.Info("engine: job object failed: " + e.Message); }
    }

    private void StopProcess()
    {
        Client = null;
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); }
        catch (Exception e) { Log.Info("engine: could not stop the old engine process: " + e.Message); }
        _proc?.Dispose(); _proc = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopProcess();
        if (!_job.IsNull) PInvoke.CloseHandle(_job);
        _http.Dispose();
    }
}
