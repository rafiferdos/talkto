using System.Net;
using System.Text;
using Talkto.Core.Audio;
using Talkto.Core.Cleanup;
using Talkto.Core.Engine;
using Talkto.Core.Settings;

namespace Talkto.Core.Tests;

public class WavWriterTests
{
    [Fact]
    public void Header_is_a_valid_16k_mono_pcm16_riff()
    {
        var h = WavWriter.Header(32000, 16000);
        Assert.Equal(44, h.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(h, 0, 4));
        Assert.Equal(36 + 32000, BitConverter.ToInt32(h, 4));
        Assert.Equal("WAVEfmt ", Encoding.ASCII.GetString(h, 8, 8));
        Assert.Equal(16, BitConverter.ToInt32(h, 16));
        Assert.Equal(1, BitConverter.ToInt16(h, 20));      // PCM
        Assert.Equal(1, BitConverter.ToInt16(h, 22));      // mono
        Assert.Equal(16000, BitConverter.ToInt32(h, 24));
        Assert.Equal(32000, BitConverter.ToInt32(h, 28));  // byte rate
        Assert.Equal(2, BitConverter.ToInt16(h, 32));      // block align
        Assert.Equal(16, BitConverter.ToInt16(h, 34));
        Assert.Equal("data", Encoding.ASCII.GetString(h, 36, 4));
        Assert.Equal(32000, BitConverter.ToInt32(h, 40));
    }

    [Fact]
    public void ToWavBytes_and_Write_agree_and_duration_is_correct()
    {
        var pcm = new byte[16000 * 2 * 3]; // 3 s
        var bytes = WavWriter.ToWavBytes(pcm);
        Assert.Equal(44 + pcm.Length, bytes.Length);
        Assert.Equal(3000, WavWriter.DurationMs(pcm.Length));
        Assert.Equal(WavWriter.HeaderSize, bytes.Length - pcm.Length);
        Assert.Equal(WavWriter.SampleRate * 2, WavWriter.BytesPerSecond);

        var path = Path.Combine(Path.GetTempPath(), "talkto-" + Guid.NewGuid().ToString("N") + ".wav");
        try { WavWriter.Write(path, pcm); Assert.Equal(bytes, File.ReadAllBytes(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Write_creates_missing_directories()
    {
        var dir = Path.Combine(Path.GetTempPath(), "talkto-" + Guid.NewGuid().ToString("N"), "a", "b");
        var path = Path.Combine(dir, "x.wav");
        try { WavWriter.Write(path, new byte[10]); Assert.True(File.Exists(path)); }
        finally { Directory.Delete(Path.GetDirectoryName(Path.GetDirectoryName(dir))!, true); }
    }

    [Fact]
    public void Peak_level_is_normalised_0_to_1()
    {
        Assert.Equal(0f, AudioLevel.Peak(new byte[8]));
        var loud = new byte[] { 0xFF, 0x7F, 0, 0 }; // 32767
        Assert.InRange(AudioLevel.Peak(loud), 0.99f, 1f);
        var neg = BitConverter.GetBytes((short)-16384);
        Assert.InRange(AudioLevel.Peak(neg), 0.49f, 0.51f);
        Assert.Equal(0f, AudioLevel.Peak(ReadOnlySpan<byte>.Empty));
    }
}

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "talkto-set-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var s = SettingsStore.Load(Path.Combine(_dir, "settings.json"));
        Assert.Equal("Ctrl+Win", s.Hotkey);
        Assert.Equal(EngineModels.Small, s.Model);
        Assert.False(s.AiCleanup.Enabled);
        Assert.False(s.StartWithWindows);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        var path = Path.Combine(_dir, "sub", "settings.json");
        var s = new AppSettings { Hotkey = "Alt+F9", Model = "medium", ExportFolder = @"D:\vault", MicDeviceId = "abc", StartWithWindows = true, PillAnchorX = 10, PillAnchorY = 20 };
        s.AiCleanup.Enabled = true; s.AiCleanup.BaseUrl = "http://localhost:1234/v1"; s.AiCleanup.ApiKeyProtected = "ZZZ";
        SettingsStore.Save(path, s);
        var r = SettingsStore.Load(path);
        Assert.Equal("Alt+F9", r.Hotkey);
        Assert.Equal("medium", r.Model);
        Assert.Equal(@"D:\vault", r.ExportFolder);
        Assert.Equal("abc", r.MicDeviceId);
        Assert.True(r.StartWithWindows);
        Assert.Equal(10, r.PillAnchorX); Assert.Equal(20, r.PillAnchorY);
        Assert.True(r.AiCleanup.Enabled);
        Assert.Equal("http://localhost:1234/v1", r.AiCleanup.BaseUrl);
        Assert.Equal("ZZZ", r.AiCleanup.ApiKeyProtected);
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults_and_keeps_a_backup()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{ not json");
        var s = SettingsStore.Load(path);
        Assert.Equal("Ctrl+Win", s.Hotkey);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public void Unknown_and_partial_json_still_loads()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{"Hotkey":"Alt+F9","SomethingNew":1}""");
        var s = SettingsStore.Load(path);
        Assert.Equal("Alt+F9", s.Hotkey);
        Assert.Equal(EngineModels.Small, s.Model);
    }
}

public class AiCleanupTests
{
    private sealed class H(Func<HttpRequestMessage, string, HttpResponseMessage> f) : HttpMessageHandler
    {
        public string Body = ""; public HttpRequestMessage? Req;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Req = r; Body = await r.Content!.ReadAsStringAsync(ct); return f(r, Body); }
    }

    private static readonly AiCleanupOptions Opt = new("http://localhost:1234/v1/", "gpt-x", "sk-secret", "Fix punctuation.", TimeSpan.FromSeconds(2));
    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK)
    { Content = new StringContent("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":" + System.Text.Json.JsonSerializer.Serialize(content) + "}}]}") };

    [Fact]
    public async Task Returns_cleaned_text_and_sends_auth_model_prompt_and_text()
    {
        var h = new H((_, _) => Ok("  Hello, world.  "));
        var r = await new AiCleanupClient(new HttpClient(h)).CleanAsync(Opt, "hello world", CancellationToken.None);
        Assert.Equal("Hello, world.", r.Text);
        Assert.Null(r.Error);
        Assert.Equal("http://localhost:1234/v1/chat/completions", h.Req!.RequestUri!.ToString());
        Assert.Equal("Bearer sk-secret", h.Req.Headers.Authorization!.ToString());
        Assert.Contains("gpt-x", h.Body);
        Assert.Contains("Fix punctuation.", h.Body);
        Assert.Contains("hello world", h.Body);
    }

    [Fact]
    public async Task Keeps_original_text_when_the_server_fails()
    {
        var h = new H((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var r = await new AiCleanupClient(new HttpClient(h)).CleanAsync(Opt, "keep me", CancellationToken.None);
        Assert.Equal("keep me", r.Text);
        Assert.NotNull(r.Error);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":\"\"}}]}")]
    public async Task Keeps_original_text_on_unusable_reply(string body)
    {
        var h = new H((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        var r = await new AiCleanupClient(new HttpClient(h)).CleanAsync(Opt, "keep me", CancellationToken.None);
        Assert.Equal("keep me", r.Text);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Keeps_original_text_on_network_error_and_on_timeout()
    {
        var down = new H((_, _) => throw new HttpRequestException("refused"));
        Assert.Equal("keep me", (await new AiCleanupClient(new HttpClient(down)).CleanAsync(Opt, "keep me", CancellationToken.None)).Text);

        var slow = new SlowHandler();
        var r = await new AiCleanupClient(new HttpClient(slow)).CleanAsync(Opt with { Timeout = TimeSpan.FromMilliseconds(100) }, "keep me", CancellationToken.None);
        Assert.Equal("keep me", r.Text);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Keeps_original_text_even_for_an_unusable_address()
    {
        var c = new AiCleanupClient(new HttpClient(new H((_, _) => Ok("x"))));
        var r = await c.CleanAsync(Opt with { BaseUrl = "not a url at all" }, "keep me", CancellationToken.None);
        Assert.Equal("keep me", r.Text);
        Assert.NotNull(r.Error);
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { await Task.Delay(Timeout.Infinite, ct); return null!; }
    }

    [Fact]
    public async Task Skips_the_call_for_blank_text_or_missing_config()
    {
        var h = new H((_, _) => Ok("x"));
        var c = new AiCleanupClient(new HttpClient(h));
        Assert.Equal("", (await c.CleanAsync(Opt, "", CancellationToken.None)).Text);
        Assert.Null(h.Req);
        var r = await c.CleanAsync(Opt with { BaseUrl = "" }, "text", CancellationToken.None);
        Assert.Equal("text", r.Text);
        Assert.Null(h.Req);
    }
}
