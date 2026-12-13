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
    [InlineData("small", EngineModels.Small)]
    [InlineData("Medium", EngineModels.Medium)]
    [InlineData("kitten-asr-tiny", EngineModels.Tiny)]
    [InlineData("parakeet", "parakeet")]
    [InlineData("garbage", EngineModels.Small)]
    [InlineData(null, EngineModels.Small)]
    public void Model_choice_maps_to_engine_name(string? choice, string expected) =>
        Assert.Equal(expected, EngineModels.FromChoice(choice));

    [Fact]
    public void Display_names_come_from_the_catalog_and_unknown_ones_pass_through()
    {
        Assert.Equal("Kitten Small", EngineModels.DisplayName(EngineModels.Small));
        Assert.Equal("something-else", EngineModels.DisplayName("something-else"));
    }

    [Fact]
    public async Task Other_runners_never_get_the_kitten_chunking_option_and_auto_language_is_omitted()
    {
        var h = new FakeHandler((_, _) => Json("""{"text":"hi"}"""));
        var c = new EngineClient(new HttpClient(h), "http://x");
        await c.TranscribeAsync(new byte[] { 1 }, "whisper-turbo", 75.0, CancellationToken.None, language: "auto");
        Assert.Contains("whisper-turbo:q4_k", h.LastBody);
        Assert.DoesNotContain("max_chunk_sec", h.LastBody);
        Assert.DoesNotContain("name=language", h.LastBody);
    }
}

public class ModelCatalogTests
{
    [Fact]
    public void Lists_the_eight_transcription_models_once_each()
    {
        Assert.Equal(8, ModelCatalog.All.Count);
        Assert.Equal(8, ModelCatalog.All.Select(m => m.Id).Distinct().Count());
    }

    [Fact]
    public void Only_the_enhanced_kitten_models_claim_tone_sensing()
        => Assert.Equal([EngineModels.Small, EngineModels.Medium], ModelCatalog.All.Where(m => m.Tones).Select(m => m.Id));

    [Fact]
    public void Models_whose_runner_is_built_work_and_the_rest_say_why_not()
    {
        foreach (var m in ModelCatalog.All.Where(m => m.Runner is "kitten-asr" or "whisper" or "gguf-asr")) Assert.Null(ModelCatalog.UnavailableReason(m));
        foreach (var m in ModelCatalog.All.Where(m => m.Runner is not ("kitten-asr" or "whisper" or "gguf-asr"))) Assert.False(string.IsNullOrWhiteSpace(ModelCatalog.UnavailableReason(m)));
    }

    [Fact]
    public async Task Qwen3_is_asked_for_plain_json_because_it_rejects_the_verbose_format()
    {
        var h = new FakeHandlerForCatalog();
        var c = new EngineClient(new HttpClient(h), "http://x");
        await c.TranscribeAsync(new byte[] { 1 }, "qwen3-asr", 5, CancellationToken.None);
        Assert.Contains("name=response_format", h.Body);
        Assert.DoesNotContain("verbose_json", h.Body);
        Assert.Contains("qwen3-asr:q4_k", h.Body);
    }

    private sealed class FakeHandlerForCatalog : HttpMessageHandler
    {
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Body = await r.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"text":"hi"}""") };
        }
    }

    [Fact]
    public void Unknown_models_fall_back_to_int4()
        => Assert.Equal("int4", ModelCatalog.PrecisionOf("never-heard-of-it"));
}
