using Talkto.Core.Text;

namespace Talkto.Core.Tests;

public class PastePreviewTests
{
    [Fact]
    public void Short_text_is_quoted_whole()
        => Assert.Equal("“Hello there”", PastePreview.Of("Hello there"));

    [Fact]
    public void Whitespace_and_line_breaks_collapse_to_single_spaces()
        => Assert.Equal("“a b c”", PastePreview.Of("  a\r\n b\t c  "));

    [Fact]
    public void Long_text_is_cut_at_a_word_with_the_ellipsis_inside_the_quotes()
    {
        var r = PastePreview.Of("Please remind me to send the quarterly report to Sarah by Friday");
        Assert.Equal("“Please remind me to send the quarterly report…”", r);
    }

    [Fact]
    public void A_cut_never_leaves_trailing_punctuation_before_the_ellipsis()
    {
        var r = PastePreview.Of("Hello everyone, and thank you all for joining this call today, it matters");
        Assert.DoesNotContain(",…", r);
        Assert.EndsWith("…”", r);
    }

    [Fact]
    public void One_very_long_word_is_cut_at_the_limit()
    {
        var r = PastePreview.Of(new string('x', 200));
        Assert.Equal(PastePreview.MaxLength + 2 + 1, r.Length); // x * limit, plus the ellipsis and the two quotes
    }

    [Fact]
    public void An_emoji_is_never_split_in_half()
    {
        var text = new string('x', PastePreview.MaxLength - 1) + "\U0001F600" + new string('y', 20);
        var r = PastePreview.Of(text);
        for (int i = 0; i < r.Length; i++) if (char.IsHighSurrogate(r[i])) Assert.True(i + 1 < r.Length && char.IsLowSurrogate(r[i + 1]));
    }
}
