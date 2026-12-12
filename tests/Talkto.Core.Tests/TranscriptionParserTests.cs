using Talkto.Core.Engine;

namespace Talkto.Core.Tests;

public class TranscriptionParserTests
{
    [Fact]
    public void Parses_real_engine_verbose_json()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "resp-small-10s.verbose.json"));
        var r = TranscriptionParser.Parse(json);

        Assert.StartsWith("Please remind me to send the quarterly report to Sarah", r.Text);
        Assert.DoesNotContain("[", r.Text);
        Assert.Contains("[Calm]", r.EnrichText);
        Assert.Equal("american-english", r.Accent);
        Assert.Contains("Calm", r.Tags);
        Assert.DoesNotContain(r.Tags, t => t.StartsWith("Pause"));
        Assert.Equal(9.855, r.DurationSeconds, 3);
    }

    [Fact]
    public void Plain_json_has_text_and_no_tags()
    {
        var r = TranscriptionParser.Parse("""{"effective":{"model":"x"},"text":"hello world"}""");
        Assert.Equal("hello world", r.Text);
        Assert.Equal("hello world", r.EnrichText);
        Assert.Empty(r.Tags);
        Assert.Null(r.Accent);
    }

    [Fact]
    public void Extracts_emotion_delivery_events_and_emphasis_from_markup()
    {
        var json = """
        {"text":"I'm sorry, but I couldn't stop thinking.",
         "segments":[{"enrich_text":"[Sad][Whispering]I'm (sorry), but I ((couldn't)) stop (thinking).[/Whispering][/Sad] [Sigh] [Accent='british-english']"}]}
        """;
        var r = TranscriptionParser.Parse(json);
        Assert.Equal("I'm sorry, but I couldn't stop thinking.", r.Text);
        Assert.Equal("british-english", r.Accent);
        Assert.Equal(["Sad", "Whispering", "Sigh", "emphasis:sorry", "emphasis:couldn't", "emphasis:thinking"], r.Tags);
    }

    [Fact]
    public void Multiple_segments_are_joined()
    {
        var json = """{"text":"a b","segments":[{"enrich_text":"[Calm]a[/Calm]"},{"enrich_text":"[Calm]b[/Calm]"}]}""";
        var r = TranscriptionParser.Parse(json);
        Assert.Equal(["Calm"], r.Tags);
        Assert.Contains("a", r.EnrichText);
        Assert.Contains("b", r.EnrichText);
    }

    [Fact]
    public void Missing_text_falls_back_to_segment_text_or_empty()
    {
        Assert.Equal("seg", TranscriptionParser.Parse("""{"segments":[{"text":"seg"}]}""").Text);
        Assert.Equal("", TranscriptionParser.Parse("{}").Text);
    }

    [Fact]
    public void Invalid_json_throws_EngineException()
    {
        Assert.Throws<EngineException>(() => TranscriptionParser.Parse("not json"));
    }

    [Fact]
    public void Error_body_is_reported_with_code_and_hint()
    {
        var ex = Assert.Throws<EngineException>(() => TranscriptionParser.Parse(
            """{"error":{"code":"model_not_pulled","hint":"run multimodal pull x","message":"x is not pulled"}}"""));
        Assert.Contains("model_not_pulled", ex.Message);
        Assert.Contains("x is not pulled", ex.Message);
    }
}
