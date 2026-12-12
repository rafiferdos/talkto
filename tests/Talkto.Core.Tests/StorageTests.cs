using Talkto.Core.Storage;
using Talkto.Core.Text;

namespace Talkto.Core.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "talkto-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DictationStore _store;

    public StorageTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new DictationStore(Path.Combine(_dir, "t.db"));
    }

    public void Dispose()
    {
        _store.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static DictationRecord Rec(string text, DateTime? at = null, string status = "ok") => new(
        0, at ?? DateTime.UtcNow, 3000, text + " [raw]", text, ["Calm", "emphasis:x"], "kitten-asr-small-enhanced",
        @"C:\a\b.wav", 1300, status, null);

    [Fact]
    public void Insert_then_get_round_trips_every_field()
    {
        var at = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);
        var id = _store.Insert(Rec("hello world", at));
        var r = _store.Get(id)!;
        Assert.Equal(id, r.Id);
        Assert.Equal(at, r.CreatedUtc);
        Assert.Equal(DateTimeKind.Utc, r.CreatedUtc.Kind);
        Assert.Equal("hello world", r.Text);
        Assert.Equal("hello world [raw]", r.RawText);
        Assert.Equal(["Calm", "emphasis:x"], r.Tags);
        Assert.Equal(3000, r.DurationMs);
        Assert.Equal(1300, r.LatencyMs);
        Assert.Equal(@"C:\a\b.wav", r.AudioPath);
        Assert.Equal("ok", r.Status);
        Assert.Null(r.Error);
    }

    [Fact]
    public void Get_missing_returns_null() => Assert.Null(_store.Get(12345));

    [Fact]
    public void Search_is_case_insensitive_and_newest_first()
    {
        _store.Insert(Rec("Buy MILK today", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        _store.Insert(Rec("call the bank", new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc)));
        _store.Insert(Rec("more milk please", new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc)));

        var hits = _store.Search("milk");
        Assert.Equal(["more milk please", "Buy MILK today"], hits.Select(h => h.Text));
        Assert.Equal(3, _store.Search(null).Count);
        Assert.Equal(3, _store.Search("  ").Count);
    }

    [Fact]
    public void Search_treats_like_wildcards_literally()
    {
        _store.Insert(Rec("100% sure"));
        _store.Insert(Rec("snake_case name"));
        _store.Insert(Rec("plain text"));
        Assert.Single(_store.Search("%"));
        Assert.Single(_store.Search("_"));
        Assert.Single(_store.Search("100%"));
    }

    [Fact]
    public void Search_paginates()
    {
        for (int i = 0; i < 5; i++) _store.Insert(Rec($"item {i}", new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(["item 4", "item 3"], _store.Search(null, limit: 2).Select(r => r.Text));
        Assert.Equal(["item 2", "item 1"], _store.Search(null, limit: 2, offset: 2).Select(r => r.Text));
    }

    [Fact]
    public void Delete_removes_row_once()
    {
        var id = _store.Insert(Rec("gone"));
        Assert.True(_store.Delete(id));
        Assert.False(_store.Delete(id));
        Assert.Null(_store.Get(id));
    }

    [Fact]
    public void Failed_dictation_keeps_error_and_audio()
    {
        var id = _store.Insert(Rec("", status: "failed") with { Error = "engine down" });
        var r = _store.Get(id)!;
        Assert.Equal("failed", r.Status);
        Assert.Equal("engine down", r.Error);
        Assert.Equal(@"C:\a\b.wav", r.AudioPath);
    }

    [Fact]
    public void Data_survives_reopen()
    {
        var path = Path.Combine(_dir, "persist.db");
        long id;
        using (var s = new DictationStore(path)) { id = s.Insert(Rec("persisted")); s.AddWord("a", "b"); }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var again = new DictationStore(path);
        Assert.Equal("persisted", again.Get(id)!.Text);
        Assert.Single(again.GetWords());
    }

    [Fact]
    public void Word_list_crud()
    {
        var a = _store.AddWord("kitten asr", "Kitten-ASR");
        var b = _store.AddWord("sara", "Sarah");
        Assert.Equal(2, _store.GetWords().Count);

        _store.UpdateWord(a, "kitten a s r", "Kitten-ASR");
        Assert.Contains(_store.GetWords(), w => w.Id == a && w.Find == "kitten a s r");

        _store.DeleteWord(b);
        var words = _store.GetWords();
        Assert.Single(words);
        Assert.Equal("Kitten-ASR", words[0].Replace);
    }

    [Fact]
    public void Word_list_rejects_blank_find_and_duplicate_find()
    {
        Assert.Throws<ArgumentException>(() => _store.AddWord("  ", "x"));
        _store.AddWord("dup", "1");
        Assert.Throws<ArgumentException>(() => _store.AddWord("DUP", "2"));
    }
}
