using System.Net;
using Talkto.Core.Engine;

namespace Talkto.Core.Tests;

public class EngineClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Last; public string? LastBody;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return respond(request, LastBody);
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body) };

    [Fact]
    public async Task Sends_model_with_precision_verbose_json_and_language()
    {
        var h = new FakeHandler((_, _) => Json("""{"text":"hi"}"""));
        var c = new EngineClient(new HttpClient(h), "http://127.0.0.1:47821");
        var r = await c.TranscribeAsync(new byte[] { 1, 2, 3 }, EngineModels.Small, 5.0, CancellationToken.None);

        Assert.Equal("hi", r.Text);
        Assert.Equal("http://127.0.0.1:47821/v1/audio/transcriptions", h.Last!.RequestUri!.ToString());
        Assert.Contains("kitten-asr-small-enhanced:int4", h.LastBody);
        Assert.Contains("verbose_json", h.LastBody);
        Assert.Contains("name=language", h.LastBody);
        Assert.DoesNotContain("max_chunk_sec", h.LastBody);
    }

    [Fact]
    public async Task Long_clips_ask_for_chunking()
    {
        var h = new FakeHandler((_, _) => Json("""{"text":"hi"}"""));
        var c = new EngineClient(new HttpClient(h), "http://127.0.0.1:47821");
        await c.TranscribeAsync(new byte[] { 1 }, EngineModels.Small, 75.0, CancellationToken.None);
        Assert.Contains("max_chunk_sec", h.LastBody);
    }

    [Fact]
    public async Task Http_error_becomes_EngineException_with_server_message()
    {
        var h = new FakeHandler((_, _) => Json("""{"error":{"code":"model_not_pulled","message":"nope"}}""", HttpStatusCode.ServiceUnavailable));
        var c = new EngineClient(new HttpClient(h), "http://127.0.0.1:47821");
        var ex = await Assert.ThrowsAsync<EngineException>(() => c.TranscribeAsync(new byte[] { 1 }, EngineModels.Small, 1, CancellationToken.None));
        Assert.Contains("nope", ex.Message);
    }

    [Fact]
    public async Task Connection_failure_becomes_EngineException()
    {
        var h = new FakeHandler((_, _) => throw new HttpRequestException("refused"));
        var c = new EngineClient(new HttpClient(h), "http://127.0.0.1:47821");
        await Assert.ThrowsAsync<EngineException>(() => c.TranscribeAsync(new byte[] { 1 }, EngineModels.Small, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Health_true_on_200_false_otherwise()
    {
        var ok = new EngineClient(new HttpClient(new FakeHandler((_, _) => Json("""{"status":"ok"}"""))), "http://x");
        Assert.True(await ok.IsHealthyAsync(CancellationToken.None));
        var down = new EngineClient(new HttpClient(new FakeHandler((_, _) => throw new HttpRequestException())), "http://x");
        Assert.False(await down.IsHealthyAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Health_gives_up_quickly_when_the_engine_accepts_but_never_answers()
    {
        var c = new EngineClient(new HttpClient(new NeverAnswers()), "http://x");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(await c.IsHealthyAsync(CancellationToken.None));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"took {sw.Elapsed}");
    }

    private sealed class NeverAnswers : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { await Task.Delay(Timeout.Infinite, ct); return null!; }
    }

    [Theory]
    [InlineData(EngineModels.Small, "small", "Small")]
    [InlineData(EngineModels.Medium, "medium", "Medium")]
    [InlineData("something-else", "small", "something-else")]
    public void Engine_name_maps_back_to_choice_and_display_name(string engineName, string choice, string display)
    {
        Assert.Equal(choice, EngineModels.ToChoice(engineName));
        Assert.Equal(display, EngineModels.DisplayName(engineName));
    }

    [Theory]
    [InlineData("small", EngineModels.Small)]
    [InlineData("Medium", EngineModels.Medium)]
    [InlineData("garbage", EngineModels.Small)]
    public void Model_choice_maps_to_engine_name(string choice, string expected) =>
        Assert.Equal(expected, EngineModels.FromChoice(choice));
}
