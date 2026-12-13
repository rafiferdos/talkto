using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Talkto.Core.Notes;

/// <summary>
/// Notes, checklists, labels and image/audio references in the same SQLite file as the history.
/// Opens its own connection (WAL allows two). Upgrades the file to schema 2; before the first upgrade it keeps
/// a copy next to the database (talkto.db.v1.bak) because the history is the user's data.
/// </summary>
public sealed class NoteStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();
    private const int SchemaVersion = 2;

    public NoteStore(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;");
        Migrate(path);
    }

    private void Migrate(string path)
    {
        var v = Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (v >= SchemaVersion) return;
        if (v >= 1) BackUp(path); // a fresh file has nothing to lose

        Exec("""
            CREATE TABLE IF NOT EXISTS notes(
              id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL DEFAULT '', body TEXT NOT NULL DEFAULT '',
              kind TEXT NOT NULL DEFAULT 'text', color TEXT NOT NULL DEFAULT 'Default',
              pinned INTEGER NOT NULL DEFAULT 0, archived INTEGER NOT NULL DEFAULT 0, trashed_utc TEXT,
              created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL,
              source_dictation_id INTEGER, audio_path TEXT, enrich_text TEXT, tone TEXT);
            CREATE INDEX IF NOT EXISTS idx_notes_order ON notes(pinned DESC, updated_utc DESC, id DESC);
            CREATE TABLE IF NOT EXISTS note_items(
              id INTEGER PRIMARY KEY AUTOINCREMENT, note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
              text TEXT NOT NULL, checked INTEGER NOT NULL DEFAULT 0, position INTEGER NOT NULL);
            CREATE INDEX IF NOT EXISTS idx_note_items_note ON note_items(note_id, position);
            CREATE TABLE IF NOT EXISTS labels(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL COLLATE NOCASE UNIQUE);
            CREATE TABLE IF NOT EXISTS note_labels(
              note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
              label_id INTEGER NOT NULL REFERENCES labels(id) ON DELETE CASCADE, PRIMARY KEY(note_id,label_id));
            CREATE TABLE IF NOT EXISTS note_images(
              id INTEGER PRIMARY KEY AUTOINCREMENT, note_id INTEGER NOT NULL REFERENCES notes(id) ON DELETE CASCADE,
              path TEXT NOT NULL, position INTEGER NOT NULL);
            """);
        Exec($"PRAGMA user_version={SchemaVersion};");
    }

    private void BackUp(string path)
    {
        try
        {
            Exec("PRAGMA wal_checkpoint(TRUNCATE);");
            var bak = path + ".v1.bak";
            if (!File.Exists(bak)) File.Copy(path, bak);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new IOException("Could not back up the database before upgrading it: " + e.Message, e);
        }
    }

    // ---- write ----------------------------------------------------------------------------

    /// <summary>Inserts (Id 0) or updates a note, replacing its checklist items, labels and images. Returns it as stored.</summary>
    public Note Upsert(Note n)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            var now = DateTime.UtcNow;
            long id = n.Id;
            var color = NoteColors.IsKnown(n.Color) ? n.Color : NoteColors.Default;
            if (id == 0)
            {
                id = Scalar(tx, """
                    INSERT INTO notes(title,body,kind,color,pinned,archived,trashed_utc,created_utc,updated_utc,source_dictation_id,audio_path,enrich_text,tone)
                    VALUES($t,$b,$k,$c,$p,$a,$tr,$cr,$up,$sd,$au,$en,$tn); SELECT last_insert_rowid();
                    """, Params(n, color, now)) is long l ? l : 0;
            }
            else
            {
                int changed = Exec(tx, """
                    UPDATE notes SET title=$t,body=$b,kind=$k,color=$c,pinned=$p,archived=$a,trashed_utc=$tr,updated_utc=$up,
                      source_dictation_id=$sd,audio_path=$au,enrich_text=$en,tone=$tn WHERE id=$id
                    """, [.. Params(n, color, now), ("$id", id)]);
                if (changed == 0)
                {   // the note was deleted or purged while it was open for editing: keep the user's work as a new note instead of failing
                    id = Scalar(tx, """
                        INSERT INTO notes(title,body,kind,color,pinned,archived,trashed_utc,created_utc,updated_utc,source_dictation_id,audio_path,enrich_text,tone)
                        VALUES($t,$b,$k,$c,$p,$a,$tr,$cr,$up,$sd,$au,$en,$tn); SELECT last_insert_rowid();
                        """, Params(n, color, now)) is long l2 ? l2 : 0;
                }
            }

            Run(tx, "DELETE FROM note_items WHERE note_id=$id", [("$id", id)]);
            int pos = 0;
            foreach (var it in n.Items)
                Run(tx, "INSERT INTO note_items(note_id,text,checked,position) VALUES($id,$t,$c,$p)",
                    [("$id", id), ("$t", it.Text), ("$c", it.Checked ? 1 : 0), ("$p", pos++)]);

            Run(tx, "DELETE FROM note_labels WHERE note_id=$id", [("$id", id)]);
            foreach (var name in n.Labels.Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Run(tx, "INSERT OR IGNORE INTO labels(name) VALUES($n)", [("$n", name)]);
                Run(tx, "INSERT OR IGNORE INTO note_labels(note_id,label_id) SELECT $id, id FROM labels WHERE name=$n", [("$id", id), ("$n", name)]);
            }

            Run(tx, "DELETE FROM note_images WHERE note_id=$id", [("$id", id)]);
            pos = 0;
            foreach (var p in n.Images)
                Run(tx, "INSERT INTO note_images(note_id,path,position) VALUES($id,$p,$o)", [("$id", id), ("$p", p), ("$o", pos++)]);

            tx.Commit();
            return Get(id)!;
        }
    }

    private static (string, object?)[] Params(Note n, string color, DateTime now) =>
    [
        ("$t", n.Title), ("$b", n.Body), ("$k", n.Kind == NoteKind.List ? "list" : "text"), ("$c", color),
        ("$p", n.Pinned ? 1 : 0), ("$a", n.Archived ? 1 : 0), ("$tr", n.TrashedUtc is { } t ? Iso(t) : null),
        ("$cr", Iso(n.Id == 0 ? now : n.CreatedUtc)), ("$up", Iso(now)),
        ("$sd", n.SourceDictationId), ("$au", n.AudioPath), ("$en", n.EnrichText), ("$tn", n.Tone),
    ];

    public void SetPinned(long id, bool pinned) => Exec("UPDATE notes SET pinned=$v, archived=CASE WHEN $v=1 THEN 0 ELSE archived END, updated_utc=$u WHERE id=$id", ("$v", pinned ? 1 : 0), ("$u", Iso(DateTime.UtcNow)), ("$id", id));
    /// <summary>Archiving also unpins, as Keep does.</summary>
    public void SetArchived(long id, bool archived) => Exec("UPDATE notes SET archived=$v, pinned=CASE WHEN $v=1 THEN 0 ELSE pinned END, updated_utc=$u WHERE id=$id", ("$v", archived ? 1 : 0), ("$u", Iso(DateTime.UtcNow)), ("$id", id));
    public void SetColor(long id, string color) => Exec("UPDATE notes SET color=$c, updated_utc=$u WHERE id=$id", ("$c", NoteColors.IsKnown(color) ? color : NoteColors.Default), ("$u", Iso(DateTime.UtcNow)), ("$id", id));
    /// <summary>Moves to the trash (also unpins and unarchives); the files stay until the trash is emptied.</summary>
    public void Trash(long id) => Exec("UPDATE notes SET trashed_utc=$t, pinned=0, archived=0 WHERE id=$id", ("$t", Iso(DateTime.UtcNow)), ("$id", id));
    public void Restore(long id) => Exec("UPDATE notes SET trashed_utc=NULL, updated_utc=$u WHERE id=$id", ("$u", Iso(DateTime.UtcNow)), ("$id", id));

    /// <summary>Deletes for good. Returns the audio and image files that belonged to it, for the caller to delete.</summary>
    public IReadOnlyList<string> DeletePermanently(long id) => DeleteWhere("id=$a", ("$a", id));
    public IReadOnlyList<string> EmptyTrash() => DeleteWhere("trashed_utc IS NOT NULL");
    /// <summary>Removes notes that have been in the trash longer than <paramref name="age"/> (Keep uses 7 days).</summary>
    public IReadOnlyList<string> PurgeTrash(TimeSpan age, DateTime? nowUtc = null) =>
        DeleteWhere("trashed_utc IS NOT NULL AND trashed_utc < $a", ("$a", Iso((nowUtc ?? DateTime.UtcNow) - age)));

    /// <summary>Of these files, the ones no note refers to any more (safe for the caller to delete).</summary>
    public IReadOnlyList<string> Unreferenced(IEnumerable<string> paths)
    {
        lock (_gate) return paths.Where(p => !IsReferenced(null, p)).ToList();
    }

    private bool IsReferenced(SqliteTransaction? tx, string path)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx;
        c.CommandText = "SELECT EXISTS(SELECT 1 FROM notes WHERE audio_path=$p) OR EXISTS(SELECT 1 FROM note_images WHERE path=$p)";
        c.Parameters.AddWithValue("$p", path);
        return Convert.ToInt32(c.ExecuteScalar(), CultureInfo.InvariantCulture) != 0;
    }

    private IReadOnlyList<string> DeleteWhere(string where, params (string, object?)[] ps)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            var files = new List<string>();
            files.AddRange(Strings(tx, $"SELECT audio_path FROM notes WHERE {where} AND audio_path IS NOT NULL", ps));
            files.AddRange(Strings(tx, $"SELECT path FROM note_images WHERE note_id IN (SELECT id FROM notes WHERE {where})", ps));
            Run(tx, $"DELETE FROM notes WHERE {where}", ps);
            // a file that a surviving note still points at (two notes made from one recording) must not be deleted
            files = files.Where(f => !IsReferenced(tx, f)).ToList();
            tx.Commit();
            return files;
        }
    }

    // ---- read -----------------------------------------------------------------------------

    public Note? Get(long id) => Load($"WHERE n.id=$id", [("$id", id)]).FirstOrDefault();

    /// <summary>Notes for a view, pinned first then most recently edited. Search terms must all match title, body, checklist text or a label.</summary>
    public IReadOnlyList<Note> Query(NoteFilter f, int limit = 2000)
    {
        var w = new StringBuilder();
        var ps = new List<(string, object?)>();
        switch (f.View)
        {
            case NoteView.Notes: w.Append("WHERE n.trashed_utc IS NULL AND n.archived=0"); break;
            case NoteView.Archive: w.Append("WHERE n.trashed_utc IS NULL AND n.archived=1"); break;
            default: w.Append("WHERE n.trashed_utc IS NOT NULL"); break;
        }
        int i = 0;
        foreach (var term in (f.Search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var p = "$s" + i++;
            w.Append($" AND (n.title LIKE {p} ESCAPE '\\' OR n.body LIKE {p} ESCAPE '\\' OR EXISTS(SELECT 1 FROM note_items x WHERE x.note_id=n.id AND x.text LIKE {p} ESCAPE '\\')");
            w.Append($" OR EXISTS(SELECT 1 FROM note_labels nl JOIN labels l ON l.id=nl.label_id WHERE nl.note_id=n.id AND l.name LIKE {p} ESCAPE '\\'))");
            ps.Add((p, "%" + term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
        }
        if (f.Label != null) { w.Append(" AND EXISTS(SELECT 1 FROM note_labels nl JOIN labels l ON l.id=nl.label_id WHERE nl.note_id=n.id AND l.name=$lab)"); ps.Add(("$lab", f.Label)); }
        if (f.Color != null) { w.Append(" AND n.color=$col"); ps.Add(("$col", f.Color)); }
        if (f.HasImages == true) w.Append(" AND EXISTS(SELECT 1 FROM note_images x WHERE x.note_id=n.id)");
        if (f.HasAudio == true) w.Append(" AND n.audio_path IS NOT NULL");
        if (f.Kind != null) { w.Append(" AND n.kind=$kind"); ps.Add(("$kind", f.Kind == NoteKind.List ? "list" : "text")); }
        w.Append(f.View == NoteView.Trash ? " ORDER BY n.trashed_utc DESC, n.id DESC" : " ORDER BY n.pinned DESC, n.updated_utc DESC, n.id DESC");
        w.Append(" LIMIT $limit"); ps.Add(("$limit", limit));
        return Load(w.ToString(), ps);
    }

    public IReadOnlyList<string> GetLabels() { lock (_gate) return Strings(null, "SELECT name FROM labels ORDER BY name COLLATE NOCASE", []); }

    public void RenameLabel(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName)) throw new ArgumentException("A label needs a name.", nameof(newName));
        try { Exec("UPDATE labels SET name=$n WHERE name=$o", ("$n", newName.Trim()), ("$o", oldName)); }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) { throw new ArgumentException($"A label called '{newName.Trim()}' already exists.", nameof(newName)); }
    }

    public void DeleteLabel(string name) => Exec("DELETE FROM labels WHERE name=$n", ("$n", name));

    private List<Note> Load(string whereAndOrder, IReadOnlyList<(string, object?)> ps)
    {
        lock (_gate)
        {
            var rows = new List<(long Id, string Title, string Body, string Kind, string Color, bool Pinned, bool Archived, string? Trashed, string Created, string Updated, long? Src, string? Audio, string? Enrich, string? Tone)>();
            using (var c = _db.CreateCommand())
            {
                c.CommandText = "SELECT n.id,n.title,n.body,n.kind,n.color,n.pinned,n.archived,n.trashed_utc,n.created_utc,n.updated_utc,n.source_dictation_id,n.audio_path,n.enrich_text,n.tone FROM notes n " + whereAndOrder;
                Bind(c, ps);
                using var r = c.ExecuteReader();
                while (r.Read())
                    rows.Add((r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) != 0, r.GetInt32(6) != 0,
                        r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetInt64(10),
                        r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13)));
            }
            if (rows.Count == 0) return [];

            var ids = string.Join(',', rows.Select(r => r.Id)); // longs from our own query, safe to inline
            var items = new Dictionary<long, List<NoteItem>>();
            var labels = new Dictionary<long, List<string>>();
            var images = new Dictionary<long, List<string>>();
            foreach (var (nid, a, b, c2) in Quad($"SELECT note_id,id,text,checked FROM note_items WHERE note_id IN ({ids}) ORDER BY note_id,position"))
                Add(items, nid, new NoteItem(long.Parse(a, CultureInfo.InvariantCulture), b, c2 == "1"));
            foreach (var (nid, name, _, _) in Quad($"SELECT nl.note_id,l.name,'','' FROM note_labels nl JOIN labels l ON l.id=nl.label_id WHERE nl.note_id IN ({ids}) ORDER BY l.name COLLATE NOCASE"))
                Add(labels, nid, name);
            foreach (var (nid, path, _, _) in Quad($"SELECT note_id,path,'','' FROM note_images WHERE note_id IN ({ids}) ORDER BY note_id,position"))
                Add(images, nid, path);

            return rows.Select(r => new Note(r.Id, r.Title, r.Body, r.Kind == "list" ? NoteKind.List : NoteKind.Text, r.Color, r.Pinned, r.Archived,
                r.Trashed == null ? null : Parse(r.Trashed), Parse(r.Created), Parse(r.Updated), r.Src, r.Audio, r.Enrich, r.Tone,
                items.GetValueOrDefault(r.Id) ?? [], labels.GetValueOrDefault(r.Id) ?? [], images.GetValueOrDefault(r.Id) ?? [])).ToList();
        }
    }

    private List<(long, string, string, string)> Quad(string sql)
    {
        var list = new List<(long, string, string, string)>();
        using var c = _db.CreateCommand();
        c.CommandText = sql;
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetValue(1).ToString() ?? "", r.GetString(2), r.GetValue(3).ToString() ?? ""));
        return list;
    }

    private static void Add<T>(Dictionary<long, List<T>> d, long key, T value)
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = [];
        l.Add(value);
    }

    // ---- plumbing -------------------------------------------------------------------------

    private static string Iso(DateTime t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTime Parse(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static void Bind(SqliteCommand c, IEnumerable<(string Name, object? Value)> ps)
    {
        foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v ?? DBNull.Value);
    }

    private void Run(SqliteTransaction tx, string sql, IEnumerable<(string, object?)> ps) => Exec(tx, sql, ps);

    private int Exec(SqliteTransaction tx, string sql, IEnumerable<(string, object?)> ps)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx; c.CommandText = sql; Bind(c, ps); return c.ExecuteNonQuery();
    }

    private object? Scalar(SqliteTransaction tx, string sql, IEnumerable<(string, object?)> ps)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx; c.CommandText = sql; Bind(c, ps); return c.ExecuteScalar();
    }

    private List<string> Strings(SqliteTransaction? tx, string sql, IEnumerable<(string, object?)> ps)
    {
        using var c = _db.CreateCommand();
        c.Transaction = tx; c.CommandText = sql; Bind(c, ps);
        var list = new List<string>();
        using var r = c.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private void Exec(string sql, params (string, object?)[] ps)
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            c.CommandText = sql; Bind(c, ps); c.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql) { lock (_gate) { using var c = _db.CreateCommand(); c.CommandText = sql; return c.ExecuteScalar(); } }

    public void Dispose() { lock (_gate) _db.Dispose(); }
}
