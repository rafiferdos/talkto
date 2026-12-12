using Talkto.Core.Export;
using Talkto.Core.Storage;

namespace Talkto.Core.Tests;

public sealed class MarkdownExporterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "talkto-md-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly DateTime At = new(2026, 12, 12, 11, 30, 0, DateTimeKind.Utc);

    private static DictationRecord Rec(string text, string[]? tags = null) => new(
        7, At, 12_500, text, text, tags ?? [], "kitten-asr-small-enhanced", null, 1300, "ok", null);

    [Fact]
    public void Creates_folder_and_names_file_from_local_time_and_first_words()
    {
        var path = MarkdownExporter.Export(Rec("Please remind me to send the report to Sarah today"), Path.Combine(_dir, "vault", "inbox"));
        Assert.True(File.Exists(path));
        var local = At.ToLocalTime();
        Assert.Equal($"{local:yyyy-MM-dd HHmm} - Please remind me to send the report.md", Path.GetFileName(path));
    }

    [Fact]
    public void Content_has_frontmatter_and_body()
    {
        var path = MarkdownExporter.Export(Rec("Hello there.", ["Calm", "emphasis:there"]), _dir);
        var md = File.ReadAllText(path);
        Assert.StartsWith("---\n", md.Replace("\r\n", "\n"));
        var n = md.Replace("\r\n", "\n");
        Assert.Contains("created: " + At.ToLocalTime().ToString("yyyy-MM-ddTHH:mm:sszzz"), n);
        Assert.Contains("duration: 12.5", n);
        Assert.Contains("model: kitten-asr-small-enhanced", n);
        Assert.Contains("tags: [talkto, Calm, emphasis-there]", n);
        Assert.EndsWith("---\n\nHello there.\n", n);
    }

    [Fact]
    public void Invalid_filename_characters_are_removed()
    {
        var path = MarkdownExporter.Export(Rec("what: is <this> | a \"test\"? yes/no\\maybe*"), _dir);
        var name = Path.GetFileName(path);
        Assert.DoesNotContain(name, c => "<>:\"/\\|?*".Contains(c));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Existing_file_is_never_overwritten()
    {
        var p1 = MarkdownExporter.Export(Rec("same words here"), _dir);
        var p2 = MarkdownExporter.Export(Rec("same words here"), _dir);
        var p3 = MarkdownExporter.Export(Rec("same words here"), _dir);
        Assert.Equal(3, new[] { p1, p2, p3 }.Distinct().Count());
        Assert.EndsWith(" (2).md", p2);
        Assert.EndsWith(" (3).md", p3);
    }

    [Fact]
    public void Empty_text_gets_a_fallback_name()
    {
        var path = MarkdownExporter.Export(Rec(""), _dir);
        Assert.Contains("dictation", Path.GetFileName(path));
    }

    [Fact]
    public void Very_long_text_gives_a_short_filename()
    {
        var path = MarkdownExporter.Export(Rec(string.Join(' ', Enumerable.Repeat("supercalifragilistic", 30))), _dir);
        Assert.True(Path.GetFileName(path).Length < 120);
    }
}
