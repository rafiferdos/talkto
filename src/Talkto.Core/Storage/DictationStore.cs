using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Talkto.Core.Text;

namespace Talkto.Core.Storage;

public sealed record DictationRecord(
    long Id, DateTime CreatedUtc, int DurationMs, string RawText, string Text, IReadOnlyList<string> Tags,
    string Model, string? AudioPath, int LatencyMs, string Status, string? Error);

[JsonSerializable(typeof(string[]))]
internal sealed partial class StoreJson : JsonSerializerContext;

/// <summary>SQLite history + word list. One long-lived connection guarded by a lock.</summary>
public sealed class DictationStore : IDisposable
{
    private readonly SqliteConnection _db;
    private readonly object _gate = new();

    public DictationStore(string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _db.Open();
        ExecNonQuery("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        Migrate();
    }

    private void Migrate()
    {
        var v = Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (v < 1)
        {
            ExecNonQuery("""
                CREATE TABLE dictations(
                  id INTEGER PRIMARY KEY AUTOINCREMENT, created_utc TEXT NOT NULL, duration_ms INTEGER NOT NULL,
                  raw_text TEXT NOT NULL, text TEXT NOT NULL, tags_json TEXT NOT NULL, model TEXT NOT NULL,
                  audio_path TEXT, latency_ms INTEGER NOT NULL, status TEXT NOT NULL, error TEXT);
                CREATE INDEX idx_dictations_created ON dictations(created_utc DESC, id DESC);
                CREATE TABLE words(
                  id INTEGER PRIMARY KEY AUTOINCREMENT, find TEXT NOT NULL COLLATE NOCASE UNIQUE, replace TEXT NOT NULL);
                PRAGMA user_version=1;
                """);
        }
    }

    public long Insert(DictationRecord r)
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            c.CommandText = """
                INSERT INTO dictations(created_utc,duration_ms,raw_text,text,tags_json,model,audio_path,latency_ms,status,error)
                VALUES($c,$d,$raw,$t,$tags,$m,$a,$l,$s,$e); SELECT last_insert_rowid();
                """;
            c.Parameters.AddWithValue("$c", r.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            c.Parameters.AddWithValue("$d", r.DurationMs);
            c.Parameters.AddWithValue("$raw", r.RawText);
            c.Parameters.AddWithValue("$t", r.Text);
            c.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(r.Tags.ToArray(), StoreJson.Default.StringArray));
            c.Parameters.AddWithValue("$m", r.Model);
            c.Parameters.AddWithValue("$a", (object?)r.AudioPath ?? DBNull.Value);
            c.Parameters.AddWithValue("$l", r.LatencyMs);
            c.Parameters.AddWithValue("$s", r.Status);
            c.Parameters.AddWithValue("$e", (object?)r.Error ?? DBNull.Value);
            return Convert.ToInt64(c.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    private const string Cols = "id,created_utc,duration_ms,raw_text,text,tags_json,model,audio_path,latency_ms,status,error";

    private static DictationRecord Read(SqliteDataReader r) => new(
        r.GetInt64(0),
        DateTime.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        r.GetInt32(2), r.GetString(3), r.GetString(4),
        JsonSerializer.Deserialize(r.GetString(5), StoreJson.Default.StringArray) ?? [],
        r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetInt32(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10));

    public DictationRecord? Get(long id)
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            c.CommandText = $"SELECT {Cols} FROM dictations WHERE id=$id";
            c.Parameters.AddWithValue("$id", id);
            using var r = c.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }
    }

    public IReadOnlyList<DictationRecord> Search(string? query, int limit = 200, int offset = 0)
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            var q = query?.Trim();
            var where = string.IsNullOrEmpty(q) ? "" : "WHERE text LIKE $q ESCAPE '\\'";
            c.CommandText = $"SELECT {Cols} FROM dictations {where} ORDER BY created_utc DESC, id DESC LIMIT $lim OFFSET $off";
            if (!string.IsNullOrEmpty(q))
                c.Parameters.AddWithValue("$q", "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            c.Parameters.AddWithValue("$lim", limit);
            c.Parameters.AddWithValue("$off", offset);
            var list = new List<DictationRecord>();
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(Read(r));
            return list;
        }
    }

    public bool Delete(long id) => ExecNonQuery("DELETE FROM dictations WHERE id=$id", ("$id", id)) > 0;

    public IReadOnlyList<WordEntry> GetWords()
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            c.CommandText = "SELECT id,find,replace FROM words ORDER BY find COLLATE NOCASE";
            var list = new List<WordEntry>();
            using var r = c.ExecuteReader();
            while (r.Read()) list.Add(new WordEntry(r.GetString(1), r.GetString(2), r.GetInt64(0)));
            return list;
        }
    }

    public long AddWord(string find, string replace)
    {
        RequireFind(find);
        try
        {
            lock (_gate)
            {
                using var c = _db.CreateCommand();
                c.CommandText = "INSERT INTO words(find,replace) VALUES($f,$r); SELECT last_insert_rowid();";
                c.Parameters.AddWithValue("$f", find); c.Parameters.AddWithValue("$r", replace);
                return Convert.ToInt64(c.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }
        catch (SqliteException e) when (IsUniqueViolation(e)) { throw DuplicateWord(find); }
    }

    public void UpdateWord(long id, string find, string replace)
    {
        RequireFind(find);
        try { ExecNonQuery("UPDATE words SET find=$f, replace=$r WHERE id=$id", ("$f", find), ("$r", replace), ("$id", id)); }
        catch (SqliteException e) when (IsUniqueViolation(e)) { throw DuplicateWord(find); }
    }

    private static bool IsUniqueViolation(SqliteException e) => e.SqliteErrorCode == 19; // SQLITE_CONSTRAINT
    private static ArgumentException DuplicateWord(string find) => new($"'{find}' is already in the word list.", nameof(find));

    public void DeleteWord(long id) => ExecNonQuery("DELETE FROM words WHERE id=$id", ("$id", id));

    private static void RequireFind(string find)
    {
        if (string.IsNullOrWhiteSpace(find)) throw new ArgumentException("The word to find can't be empty.", nameof(find));
    }

    private int ExecNonQuery(string sql, params (string Name, object Value)[] ps)
    {
        lock (_gate)
        {
            using var c = _db.CreateCommand();
            c.CommandText = sql;
            foreach (var (n, v) in ps) c.Parameters.AddWithValue(n, v);
            return c.ExecuteNonQuery();
        }
    }

    private object? Scalar(string sql) { lock (_gate) { using var c = _db.CreateCommand(); c.CommandText = sql; return c.ExecuteScalar(); } }

    public void Dispose() { lock (_gate) _db.Dispose(); }
}
