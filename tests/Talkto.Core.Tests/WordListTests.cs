using Talkto.Core.Text;

namespace Talkto.Core.Tests;

public class WordListTests
{
    private static WordEntry E(string f, string r) => new(f, r);

    [Fact]
    public void Replaces_whole_words_case_insensitively()
    {
        var r = WordList.Apply("Kitten asr is great, kitten ASR!", [E("kitten asr", "Kitten-ASR")]);
        Assert.Equal("Kitten-ASR is great, Kitten-ASR!", r);
    }

    [Fact]
    public void Does_not_replace_inside_longer_words()
    {
        Assert.Equal("catalog cat", WordList.Apply("catalog cat", [E("cat", "cat")]));
        Assert.Equal("catalog DOG", WordList.Apply("catalog cat", [E("cat", "DOG")]));
    }

    [Fact]
    public void Replacement_is_literal_not_a_regex_template()
    {
        Assert.Equal("price is $1 and $&", WordList.Apply("price is dollar", [E("dollar", "$1 and $&")]));
    }

    [Fact]
    public void Find_text_with_regex_characters_is_literal()
    {
        Assert.Equal("use C# today", WordList.Apply("use c sharp today", [E("c sharp", "C#")]));
        Assert.Equal("a+b", WordList.Apply("a plus b", [E("a plus b", "a+b")]));
        Assert.Equal("x", WordList.Apply("(", [E("(", "x")]));
    }

    [Fact]
    public void Longer_find_wins_over_its_prefix()
    {
        var r = WordList.Apply("open ai rocks", [E("open", "OPEN"), E("open ai", "OpenAI")]);
        Assert.Equal("OpenAI rocks", r);
    }

    [Fact]
    public void Blank_find_and_empty_list_are_ignored()
    {
        Assert.Equal("hello", WordList.Apply("hello", [E("", "x"), E("  ", "y")]));
        Assert.Equal("hello", WordList.Apply("hello", []));
    }

    [Fact]
    public void Empty_replacement_deletes_the_word()
    {
        Assert.Equal("so I think", WordList.Apply("so um I think", [E("um ", "")]));
    }

    [Fact]
    public void Matches_next_to_punctuation()
    {
        Assert.Equal("Hi, Sarah.", WordList.Apply("Hi, sara.", [E("sara", "Sarah")]));
    }
}
