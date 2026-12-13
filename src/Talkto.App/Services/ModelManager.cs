using System.Diagnostics;
using System.Text.Json;
using Talkto.Core.Engine;

namespace Talkto.App.Services;

/// <summary>How far a download has got. <see cref="Fraction"/> is null when the model's size is not known (the page then shows megabytes).</summary>
internal readonly record struct DownloadProgress(long Bytes, double? Fraction);

/// <summary>
/// Downloads, lists and removes speech models by running the engine's own CLI (`multimodal pull|list|rm`).
/// The CLI prints nothing while it downloads when its output is redirected, so progress is read from how much the
/// model cache grew since the download started. Downloads resume if cancelled and started again.
/// </summary>
internal sealed class ModelManager
{
    private readonly EngineHost _engine;
    private readonly object _gate = new();
    private HashSet<string> _installed = [];

    public ModelManager(EngineHost engine) => _engine = engine;

    private readonly Dictionary<string, (CancellationTokenSource Cts, DownloadProgress Last)> _active = [];

    /// <summary>A download's progress (any thread). Downloads belong to the manager, not to a page, so leaving the Models page never loses one.</summary>
    public event Action<string, DownloadProgress>? DownloadProgressed;
    /// <summary>A download finished: the model id and an error message, or null if it succeeded (any thread).</summary>
    public event Action<string, string?>? DownloadEnded;

    public bool IsDownloading(string id) { lock (_gate) return _active.ContainsKey(id); }
    public DownloadProgress? ProgressOf(string id) { lock (_gate) return _active.TryGetValue(id, out var a) ? a.Last : null; }
    public void Cancel(string id) { lock (_gate) { if (_active.TryGetValue(id, out var a)) a.Cts.Cancel(); } }

    private sealed class Callback(Action<DownloadProgress> act) : IProgress<DownloadProgress> { public void Report(DownloadProgress v) => act(v); }

    /// <summary>Starts a download in the background (does nothing if that model is already downloading).</summary>
    public void StartDownload(string id)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_active.ContainsKey(id)) return;
            cts = new CancellationTokenSource();
            _active[id] = (cts, new DownloadProgress(0, null));
        }
        _ = Task.Run(async () =>
        {
            string? error = null;
            try
            {
                await PullAsync(id, new Callback(p => { lock (_gate) { if (_active.ContainsKey(id)) _active[id] = (cts, p); } DownloadProgressed?.Invoke(id, p); }), cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { error = "Download paused. Press Download to continue where it stopped."; }
            catch (EngineException e) { error = e.Message; }
            finally
            {
                lock (_gate) _active.Remove(id);
                cts.Dispose();
                DownloadEnded?.Invoke(id, error);
            }
        });
    }

    /// <summary>Raised (on any thread) after the installed set changed.</summary>
    public event Action? Changed;

    /// <summary>True if the engine has this model in the precision the app uses. Uses the last refresh.</summary>
    public bool IsInstalled(string id) { lock (_gate) return _installed.Contains(id); }
    public bool AnyInstalled { get { lock (_gate) return _installed.Count > 0; } }

    private static string CacheRoot =>
        Environment.GetEnvironmentVariable("MULTIMODAL_HOME") is { Length: > 0 } h ? h
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "multimodal");
    public static string ModelsDir => Path.Combine(CacheRoot, "models");

    /// <summary>Total bytes of every downloaded model on disk.</summary>
    public static long DiskUsage() => DirSize(ModelsDir);

    private static long DirSize(string dir)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Re-reads `multimodal list --json`. A failure keeps the previous answer and is logged.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var (exit, output, err) = await RunAsync("list --json", ct).ConfigureAwait(false);
            if (exit != 0) { Log.Info($"models: list failed ({exit}): {err.Trim()}"); return; }
            var found = new HashSet<string>();
            using var doc = JsonDocument.Parse(output);
            foreach (var m in doc.RootElement.GetProperty("models").EnumerateArray())
            {
                var id = m.GetProperty("id").GetString();
                if (id == null || !m.TryGetProperty("pulled", out var pulled)) continue;
                var want = ModelCatalog.PrecisionOf(id);
                if (pulled.EnumerateArray().Any(p => p.GetString() == want)) found.Add(id);
            }
            bool changed;
            lock (_gate) { changed = !_installed.SetEquals(found); _installed = found; }
            if (changed) Changed?.Invoke();
        }
        catch (Exception e) when (e is EngineException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Info("models: could not read the list: " + e.Message);
        }
    }

    /// <summary>Downloads a model. Throws <see cref="EngineException"/> with a plain-words message on failure; <see cref="OperationCanceledException"/> when cancelled (the partial download is kept and resumes).</summary>
    public async Task PullAsync(string id, IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        var info = ModelCatalog.Find(id) ?? throw new EngineException("Unknown model.");
        if (ModelCatalog.UnavailableReason(info) is { } why) throw new EngineException(why);

        long baseline = DirSize(ModelsDir), expected = info.DownloadMb * 1024L * 1024L;
        var pull = RunAsync($"pull {id}:{info.Precision}", ct);
        while (!pull.IsCompleted)
        {
            long got = Math.Max(0, DirSize(ModelsDir) - baseline);
            progress?.Report(new DownloadProgress(got, expected > 0 ? Math.Min(0.99, got / (double)expected) : null));
            await Task.WhenAny(pull, Task.Delay(400, CancellationToken.None)).ConfigureAwait(false);
        }
        var (exit, _, err) = await pull.ConfigureAwait(false);
        if (exit != 0)
        {
            Log.Info($"models: pull {id} failed ({exit}): {err.Trim()}");
            throw new EngineException(exit == 3
                ? "The download failed or was not complete. Check your internet connection and try again; it picks up where it stopped."
                : "The engine could not download this model" + (err.Trim().Length > 0 ? ": " + err.Trim().Split('\n')[0] : "."));
        }
        progress?.Report(new DownloadProgress(DirSize(ModelsDir) - baseline, 1));
        Log.Info($"models: {id} downloaded");
        await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string id)
    {
        var (exit, _, err) = await RunAsync($"rm {id}:{ModelCatalog.PrecisionOf(id)}", CancellationToken.None).ConfigureAwait(false);
        if (exit != 0) throw new EngineException("Could not remove the model: " + err.Trim().Split('\n')[0]);
        await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Runs the engine CLI hidden. Tied to the app's lifetime, so closing talkto also stops a download.</summary>
    private async Task<(int Exit, string Out, string Err)> RunAsync(string args, CancellationToken ct)
    {
        var bin = Paths.EngineBin() ?? throw new EngineException("The speech engine was not found. Reinstall talkto.");
        var psi = new ProcessStartInfo(Path.Combine(bin, "multimodal.exe"), args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        psi.Environment["MULTIMODAL_RUNNER_DIR"] = bin;
        using var p = Process.Start(psi) ?? throw new EngineException("Could not start the speech engine.");
        _engine.BindToLifetime(p);
        var o = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var e = p.StandardError.ReadToEndAsync(CancellationToken.None);
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            throw;
        }
        return (p.ExitCode, await o.ConfigureAwait(false), await e.ConfigureAwait(false));
    }
}
