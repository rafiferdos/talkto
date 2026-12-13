using Talkto.Core.Notes;
using Talkto.Core.Storage;

namespace Talkto.Core.Tests;

public sealed class NoteStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "talkto-notes-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "talkto.db");
    private NoteStore Open() => new(Db);

    public NoteStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static Note N(string title, string body = "", NoteKind kind = NoteKind.Text) => Note.Blank(kind) with { Title = title, Body = body };

    [Fact]
    public void A_v1_database_upgrades_without_losing_the_history_and_leaves_a_backup()
    {
        using (var old = new DictationStore(Db))
        {
            old.Insert(new DictationRecord(0, DateTime.UtcNow, 1000, "raw", "hello world", ["Calm"], "kitten-asr-small-enhanced", null, 900, "ok", null));
            old.AddWord("kubernetes", "Kubernetes");
        }
        using (var notes = Open())
        {
            notes.Upsert(N("first"));
        }
        using var again = new DictationStore(Db);
        Assert.Single(again.Search(null));
        Assert.Equal("hello world", again.Search(null)[0].Text);
        Assert.Single(again.GetWords());
        Assert.True(File.Exists(Db + ".v1.bak"));
    }

    [Fact]
    public void A_fresh_database_makes_no_backup()
    {
        using var s = Open();
        Assert.False(File.Exists(Db + ".v1.bak"));
    }

    [Fact]
    public void A_note_round_trips_with_items_labels_images_and_flags()
    {
        using var s = Open();
        var saved = s.Upsert(N("Groceries", kind: NoteKind.List) with
        {
            Color = "Teal", Pinned = true,
            Items = [new(0, "milk", false), new(0, "eggs", true)],
            Labels = ["home", "Home", " shop "], Images = ["a.png", "b.png"],
            AudioPath = "x.wav", EnrichText = "[Calm]hi[/Calm]", Tone = "Calm", SourceDictationId = 7,
        });
        Assert.NotEqual(0, saved.Id);
        var got = s.Get(saved.Id)!;
        Assert.Equal(NoteKind.List, got.Kind);
        Assert.Equal("Teal", got.Color);
        Assert.True(got.Pinned);
        Assert.Equal(["milk", "eggs"], got.Items.Select(i => i.Text));
        Assert.Equal([false, true], got.Items.Select(i => i.Checked));
        Assert.Equal(["home", "shop"], got.Labels); // case-insensitive duplicate dropped, trimmed
        Assert.Equal(["a.png", "b.png"], got.Images);
        Assert.Equal("x.wav", got.AudioPath);
        Assert.Equal("Calm", got.Tone);
        Assert.Equal(7, got.SourceDictationId);
    }

    [Fact]
    public void Updating_replaces_items_and_keeps_the_creation_time()
    {
        using var s = Open();
        var a = s.Upsert(N("t", kind: NoteKind.List) with { Items = [new(0, "one", false)] });
        var b = s.Upsert(a with { Items = [new(0, "two", false), new(0, "three", false)], Title = "t2" });
        Assert.Equal(a.Id, b.Id);
        Assert.Equal(["two", "three"], b.Items.Select(i => i.Text));
        Assert.Equal("t2", b.Title);
        Assert.Equal(a.CreatedUtc, b.CreatedUtc);
    }

    [Fact]
    public void An_unknown_colour_is_stored_as_default()
    {
        using var s = Open();
        Assert.Equal("Default", s.Upsert(N("x") with { Color = "Chartreuse" }).Color);
    }

    [Fact]
    public void Pinned_notes_come_first_then_the_most_recently_edited()
    {
        using var s = Open();
        var a = s.Upsert(N("a")); Thread.Sleep(5);
        var b = s.Upsert(N("b")); Thread.Sleep(5);
        var c = s.Upsert(N("c")); s.SetPinned(a.Id, true);
        Assert.Equal(["a", "c", "b"], s.Query(new NoteFilter()).Select(n => n.Title));
    }

    [Fact]
    public void Archive_unpins_and_moves_between_views_and_trash_hides_everywhere()
    {
        using var s = Open();
        var a = s.Upsert(N("a") with { Pinned = true });
        s.SetArchived(a.Id, true);
        Assert.Empty(s.Query(new NoteFilter()));
        var arch = Assert.Single(s.Query(new NoteFilter(NoteView.Archive)));
        Assert.False(arch.Pinned);
        s.Trash(a.Id);
        Assert.Empty(s.Query(new NoteFilter(NoteView.Archive)));
        Assert.Single(s.Query(new NoteFilter(NoteView.Trash)));
        s.Restore(a.Id);
        Assert.Single(s.Query(new NoteFilter()));
    }

    [Fact]
    public void Search_needs_every_word_and_looks_in_title_body_items_and_labels_and_escapes_wildcards()
    {
        using var s = Open();
        s.Upsert(N("Trip", "book the hotel"));
        s.Upsert(N("Shopping", kind: NoteKind.List) with { Items = [new(0, "oat milk", false)], Labels = ["errands"] });
        s.Upsert(N("100% done", "x_y"));
        Assert.Single(s.Query(new NoteFilter(Search: "hotel trip")));
        Assert.Single(s.Query(new NoteFilter(Search: "OAT")));
        Assert.Single(s.Query(new NoteFilter(Search: "errands")));
        Assert.Empty(s.Query(new NoteFilter(Search: "hotel milk")));
        Assert.Single(s.Query(new NoteFilter(Search: "100%")));
        Assert.Single(s.Query(new NoteFilter(Search: "x_y")));
        Assert.Empty(s.Query(new NoteFilter(Search: "x_z")));
    }

    [Fact]
    public void Filters_by_label_colour_kind_images_and_audio()
    {
        using var s = Open();
        s.Upsert(N("a") with { Labels = ["work"], Color = "Red" });
        s.Upsert(N("b", kind: NoteKind.List) with { Images = ["i.png"] });
        s.Upsert(N("c") with { AudioPath = "c.wav" });
        Assert.Equal(["a"], s.Query(new NoteFilter(Label: "work")).Select(n => n.Title));
        Assert.Equal(["a"], s.Query(new NoteFilter(Color: "Red")).Select(n => n.Title));
        Assert.Equal(["b"], s.Query(new NoteFilter(Kind: NoteKind.List)).Select(n => n.Title));
        Assert.Equal(["b"], s.Query(new NoteFilter(HasImages: true)).Select(n => n.Title));
        Assert.Equal(["c"], s.Query(new NoteFilter(HasAudio: true)).Select(n => n.Title));
    }

    [Fact]
    public void Deleting_for_good_returns_the_files_and_removes_the_children()
    {
        using var s = Open();
        var n = s.Upsert(N("a") with { Images = ["i1.png", "i2.png"], AudioPath = "a.wav", Labels = ["l"], Items = [new(0, "x", false)] });
        var files = s.DeletePermanently(n.Id);
        Assert.Equal(["a.wav", "i1.png", "i2.png"], files.OrderBy(f => f));
        Assert.Null(s.Get(n.Id));
        Assert.Empty(s.Query(new NoteFilter(Label: "l")));
    }

    [Fact]
    public void A_file_two_notes_share_is_not_reported_for_deletion_until_the_last_one_goes()
    {
        using var s = Open();
        var a = s.Upsert(N("a") with { AudioPath = "shared.wav", Images = ["p.png"] });
        var b = s.Upsert(N("b") with { AudioPath = "shared.wav", Images = ["p.png"] });
        Assert.Empty(s.DeletePermanently(a.Id));
        Assert.Equal(["p.png", "shared.wav"], s.DeletePermanently(b.Id).OrderBy(x => x));
    }

    [Fact]
    public void Saving_a_note_that_was_deleted_meanwhile_keeps_the_work_as_a_new_note()
    {
        using var s = Open();
        var n = s.Upsert(N("draft") with { Items = [new(0, "x", false)], Labels = ["l"] });
        s.DeletePermanently(n.Id);
        var back = s.Upsert(n with { Title = "draft v2" });
        Assert.NotEqual(n.Id, back.Id);
        Assert.Equal("draft v2", back.Title);
        Assert.Equal(["x"], back.Items.Select(i => i.Text));
    }

    [Fact]
    public void Unreferenced_lists_only_files_no_note_uses()
    {
        using var s = Open();
        s.Upsert(N("a") with { Images = ["keep.png"] });
        Assert.Equal(["gone.png"], s.Unreferenced(["keep.png", "gone.png"]));
    }

    [Fact]
    public void The_trash_purge_only_takes_notes_older_than_the_age()
    {
        using var s = Open();
        var old = s.Upsert(N("old") with { AudioPath = "old.wav" });
        var fresh = s.Upsert(N("fresh"));
        s.Trash(old.Id); s.Trash(fresh.Id);
        var files = s.PurgeTrash(TimeSpan.FromDays(7), DateTime.UtcNow.AddDays(6));
        Assert.Empty(files);                       // only 6 days in the trash
        files = s.PurgeTrash(TimeSpan.FromDays(7), DateTime.UtcNow.AddDays(8));
        Assert.Equal(["old.wav"], files);
        Assert.Empty(s.Query(new NoteFilter(NoteView.Trash)));
    }

    [Fact]
    public void Labels_can_be_listed_renamed_and_deleted_and_a_duplicate_rename_is_refused()
    {
        using var s = Open();
        s.Upsert(N("a") with { Labels = ["work", "home"] });
        Assert.Equal(["home", "work"], s.GetLabels());
        s.RenameLabel("work", "office");
        Assert.Equal(["office"], s.Query(new NoteFilter(Label: "office"))[0].Labels.Where(l => l == "office"));
        Assert.Throws<ArgumentException>(() => s.RenameLabel("home", "OFFICE"));
        s.DeleteLabel("home");
        Assert.Equal(["office"], s.GetLabels());
        Assert.DoesNotContain("home", s.Query(new NoteFilter())[0].Labels);
    }

    [Fact]
    public void IsEmpty_ignores_whitespace_but_not_an_image_or_audio()
    {
        Assert.True(Note.Blank().IsEmpty);
        Assert.True((Note.Blank(NoteKind.List) with { Items = [new(0, "  ", false)] }).IsEmpty);
        Assert.False((Note.Blank() with { Images = ["a.png"] }).IsEmpty);
        Assert.False((Note.Blank() with { AudioPath = "a.wav" }).IsEmpty);
    }
}

public class NoteColorsTests
{
    [Fact]
    public void Text_and_secondary_text_are_readable_on_every_colour_in_both_themes()
    {
        foreach (var dark in new[] { false, true })
            foreach (var name in NoteColors.Names)
            {
                var bg = NoteColors.Hex(name, dark);
                Assert.True(NoteColors.Contrast(NoteColors.Text(dark), bg) >= 4.5, $"{name} text dark={dark}");
                Assert.True(NoteColors.Contrast(NoteColors.Secondary(dark), bg) >= 4.5, $"{name} secondary dark={dark}");
            }
    }

    [Fact]
    public void Unknown_names_fall_back_to_the_default_fill()
        => Assert.Equal(NoteColors.Hex("Default", true), NoteColors.Hex("nope", true));
}

public class NoteMarkdownTests
{
    [Fact]
    public void A_checklist_becomes_a_task_list_with_the_title_and_label_tags()
    {
        var n = Note.Blank(NoteKind.List) with
        {
            Title = "Groceries", Labels = ["home", "to do"], Tone = "Happy",
            Items = [new(1, "milk", false), new(2, "eggs", true), new(3, "  ", false)],
        };
        var md = Talkto.Core.Export.NoteMarkdown.Render(n);
        Assert.Contains("tags: [talkto, home, to-do, Happy]", md);
        Assert.Contains("# Groceries", md);
        Assert.Contains("- [ ] milk\n- [x] eggs\n", md);
        Assert.DoesNotContain("- [ ] \n", md);
    }

    [Fact]
    public void Export_never_overwrites_and_names_the_file_after_the_note()
    {
        var dir = Path.Combine(Path.GetTempPath(), "talkto-md-" + Guid.NewGuid().ToString("N"));
        try
        {
            var n = Note.Blank() with { Title = "Plan: v2?", Body = "hello" };
            var a = Talkto.Core.Export.NoteMarkdown.Export(n, dir);
            var b = Talkto.Core.Export.NoteMarkdown.Export(n, dir);
            Assert.NotEqual(a, b);
            Assert.Contains("Plan v2", Path.GetFileName(a));
            Assert.Contains("hello", File.ReadAllText(a));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
