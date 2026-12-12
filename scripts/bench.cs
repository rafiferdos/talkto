// Engine benchmark: Small vs Medium Enhanced int4 on the TTS fixtures.
// Run from the repo root:  dotnet run scripts/bench.cs [-- <engineBinDir> <fixturesDir> <outMarkdown>]
// Per model: fresh router (model unloaded) -> cold 60 s clip (includes model load) -> warm 60 s x2 -> warm 10 s x3.
// RAM = router + runner process tree, sampled every 50 ms (working set and private bytes), plus the OS peak of the runner.
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

var bin = Path.GetFullPath(args.Length > 0 ? args[0] : @"engine\build-engine\bin\Release");
var fx  = Path.GetFullPath(args.Length > 1 ? args[1] : @"tests\fixtures");
var outMd = Path.GetFullPath(args.Length > 2 ? args[2] : @"docs\results\engine-bench.md");
Directory.CreateDirectory(Path.GetDirectoryName(outMd)!);

var clips = new (string Name, string Wav, string Ref)[] {
    ("10s", Path.Combine(fx, "tts-10s.wav"), File.ReadAllText(Path.Combine(fx, "ref-10s.txt"))),
    ("60s", Path.Combine(fx, "tts-60s.wav"), File.ReadAllText(Path.Combine(fx, "ref-60s.txt"))),
};
double Dur(string wav) => (new FileInfo(wav).Length - 44) / 32000.0;

var sb = new StringBuilder();
void Say(string s) { Console.WriteLine(s); sb.AppendLine(s); }
Say($"# Engine benchmark ({DateTime.Now:yyyy-MM-dd HH:mm})");
Say($"CPU: Ryzen 7 7700, engine: {bin}");
Say("");
Say("| model | request | clip (s) | wall (s) | RTF | WER | peak WS tree (MB) | peak private tree (MB) |");
Say("|---|---|---|---|---|---|---|---|");

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
int port = 47900;
var summary = new List<string>();

foreach (var model in new[] { "kitten-asr-small-enhanced", "kitten-asr-medium-enhanced" })
{
    port++;
    var psi = new ProcessStartInfo(Path.Combine(bin, "multimodal.exe"),
        $"serve --host 127.0.0.1 --port {port} --keep-alive 5m --models {model}")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
    psi.Environment["MULTIMODAL_RUNNER_DIR"] = bin;
    using var router = Process.Start(psi)!;
    router.OutputDataReceived += (_, _) => { }; router.ErrorDataReceived += (_, _) => { };
    router.BeginOutputReadLine(); router.BeginErrorReadLine();
    var baseUrl = $"http://127.0.0.1:{port}";
    for (int i = 0; ; i++)
    {
        try { if ((await http.GetAsync(baseUrl + "/health")).IsSuccessStatusCode) break; } catch { }
        if (i > 100) throw new Exception("router did not start");
        await Task.Delay(100);
    }

    double peakWs = 0, peakPriv = 0, runnerPeakWs = 0;
    var cts = new CancellationTokenSource();
    (double ws, double priv) Sample()
    {
        double ws = 0, priv = 0;
        foreach (var p in Process.GetProcessesByName("multimodal-server").Append(router))
        {
            try { p.Refresh(); ws += p.WorkingSet64; priv += p.PrivateMemorySize64;
                  if (p.ProcessName == "multimodal-server") runnerPeakWs = Math.Max(runnerPeakWs, p.PeakWorkingSet64); } catch { }
        }
        return (ws / 1048576.0, priv / 1048576.0);
    }
    var (idleWs, idlePriv) = Sample();
    var sampler = Task.Run(async () => {
        while (!cts.IsCancellationRequested) { var (w, p) = Sample(); peakWs = Math.Max(peakWs, w); peakPriv = Math.Max(peakPriv, p); await Task.Delay(50); }
    });

    async Task<(double secs, string text, double wer)> Post(string label, (string Name, string Wav, string Ref) clip)
    {
        double w0 = peakWs, p0 = peakPriv; peakWs = 0; peakPriv = 0; // per-request peak
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(model + ":int4"), "model");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("en"), "language");
        form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(clip.Wav)), "file", Path.GetFileName(clip.Wav));
        var sw = Stopwatch.StartNew();
        using var resp = await http.PostAsync(baseUrl + "/v1/audio/transcriptions", form);
        var body = await resp.Content.ReadAsStringAsync();
        sw.Stop();
        resp.EnsureSuccessStatusCode();
        var text = JsonDocument.Parse(body).RootElement.GetProperty("text").GetString() ?? "";
        var wer = Wer(clip.Ref, text);
        var dur = Dur(clip.Wav);
        Say($"| {model} | {label} | {dur:F1} | {sw.Elapsed.TotalSeconds:F2} | {sw.Elapsed.TotalSeconds / dur:F3} | {wer:P1} | {Math.Max(peakWs, 0):F0} | {Math.Max(peakPriv, 0):F0} |");
        peakWs = Math.Max(peakWs, w0); peakPriv = Math.Max(peakPriv, p0);
        return (sw.Elapsed.TotalSeconds, text, wer);
    }

    var c60 = clips[1]; var c10 = clips[0];
    var cold = await Post("cold 60s (incl. load)", c60);
    var warm60 = new List<double>();
    for (int i = 0; i < 2; i++) warm60.Add((await Post($"warm 60s #{i + 1}", c60)).secs);
    var warm10 = new List<double>();
    for (int i = 0; i < 3; i++) warm10.Add((await Post($"warm 10s #{i + 1}", c10)).secs);
    var (loadedWs, loadedPriv) = Sample();

    cts.Cancel(); await sampler;
    summary.Add($"- **{model}**: idle router {idleWs:F0} MB; loaded tree {loadedWs:F0} MB WS / {loadedPriv:F0} MB private; " +
                $"OS peak working set of runner {runnerPeakWs / 1048576.0:F0} MB; cold 60 s clip {cold.secs:F2} s; " +
                $"warm 60 s median {Median(warm60):F2} s; warm 10 s median {Median(warm10):F2} s; WER(60 s) {cold.wer:P1}.");
    Say($"\n_{model} last transcript (60 s clip):_ {cold.text}\n");
    try { router.Kill(true); } catch { }
    await Task.Delay(1500);
}

Say("\n## Summary");
foreach (var s in summary) Say(s);
File.WriteAllText(outMd, sb.ToString());
Console.WriteLine($"\nwritten: {outMd}");

static double Median(List<double> v) { var s = v.OrderBy(x => x).ToList(); return s[s.Count / 2]; }

static string[] Norm(string t)
{
    t = Regex.Replace(t.ToLowerInvariant(), @"\[[^\]]*\]", " ");
    t = t.Replace("'", "").Replace("’", "");
    t = Regex.Replace(t, @"[^a-z0-9]+", " ");
    return t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

static double Wer(string reference, string hyp)
{
    var r = Norm(reference); var h = Norm(hyp);
    var d = new int[r.Length + 1, h.Length + 1];
    for (int i = 0; i <= r.Length; i++) d[i, 0] = i;
    for (int j = 0; j <= h.Length; j++) d[0, j] = j;
    for (int i = 1; i <= r.Length; i++)
        for (int j = 1; j <= h.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
    return r.Length == 0 ? 0 : (double)d[r.Length, h.Length] / r.Length;
}
