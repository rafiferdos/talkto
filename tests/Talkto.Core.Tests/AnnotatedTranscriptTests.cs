using System.Text.Json;
using Talkto.Core.Text;

namespace Talkto.Core.Tests;

public class AnnotatedTranscriptTests
{
    [Fact]
    public void A_real_engine_response_becomes_text_pauses_a_delivery_span_and_an_accent()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "resp-small-10s.verbose.json")));
        var enrich = doc.RootElement.GetProperty("segments")[0].GetProperty("enrich_text").GetString()!;
        var t = AnnotatedTranscript.Parse(enrich);

        Assert.Equal("american-english", t.Accent);
        Assert.Equal(2, t.Tokens.Count(x => x.Kind == ToneKind.Pause));
        Assert.Contains(t.Tokens, x => x.Kind == ToneKind.Text && x.Delivery == "Calm" && x.Text == "clock.");
        Assert.StartsWith("Please remind me to send the quarterly report", t.PlainText());
        Assert.DoesNotContain("[", t.PlainText());
        Assert.True(t.HasAnnotations);
        Assert.Null(t.DominantTone); // one word tagged Calm is noise, not a mood
    }

    [Fact]
    public void The_documented_example_nests_emotion_and_delivery_and_marks_emphasis()
    {
        var t = AnnotatedTranscript.Parse("[Sad][Whispering]I'm ((sorry)) about that[/Whispering][/Sad] [Accent='british-english']");
        var sorry = t.Tokens.Single(x => x.Text == "sorry");
        Assert.Equal(("Sad", "Whispering", 2), (sorry.Emotion, sorry.Delivery, sorry.Emphasis));
        Assert.All(t.Tokens.Where(x => x.Text.Trim().Length > 0), x => Assert.Equal("Sad", x.Emotion));
        Assert.Equal("Sad", t.DominantTone);
        Assert.Equal("british-english", t.Accent);
        Assert.Equal("I'm sorry about that", t.PlainText().Replace("  ", " "));
    }

    [Fact]
    public void Non_verbal_sounds_and_pauses_are_tokens_not_text()
    {
        var t = AnnotatedTranscript.Parse("Well [Sigh] okay [Pause_long] then [Laugh]");
        Assert.Equal([ToneKind.Text, ToneKind.Event, ToneKind.Text, ToneKind.Pause, ToneKind.Text, ToneKind.Event], t.Tokens.Select(x => x.Kind));
        Assert.Equal("Sigh", t.Tokens[1].Text);
        Assert.Equal("long", t.Tokens[3].Text);
        Assert.Equal("Well  okay  then", t.PlainText());
    }

    [Fact]
    public void An_emotion_outranks_a_longer_calm_span_of_similar_size()
    {
        var t = AnnotatedTranscript.Parse("[Calm]one two three[/Calm] [Happy]great news today[/Happy]");
        Assert.Equal("Happy", t.DominantTone);
    }

    [Fact]
    public void Calm_over_several_words_counts_as_the_tone()
        => Assert.Equal("Calm", AnnotatedTranscript.Parse("[Calm]all quiet here now[/Calm]").DominantTone);

    [Fact]
    public void Plain_text_has_no_annotations_and_ordinary_parentheses_survive()
    {
        var t = AnnotatedTranscript.Parse("It costs (about ten dollars) in total");
        Assert.False(t.HasAnnotations);
        Assert.Equal("It costs (about ten dollars) in total", t.PlainText());
    }

    [Fact]
    public void Unknown_tags_stay_visible_and_empty_input_is_fine()
    {
        Assert.Contains("[Weird]", AnnotatedTranscript.Parse("a [Weird] b").PlainText());
        var e = AnnotatedTranscript.Parse(null);
        Assert.Empty(e.Tokens);
        Assert.Null(e.Accent);
    }
}
