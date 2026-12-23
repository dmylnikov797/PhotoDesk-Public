using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PhotoDesk.Core.Upload;

public enum UploadState
{
    Pending,      // queued, not hashed yet
    Ready,        // hashed and accepted by the server's duplicate check
    Uploading,
    Done,
    Duplicate,    // already in Immich
    Unsupported,  // the server does not accept this format
    Failed,
}

public sealed record UploadItem(
    long Id, string Path, long Size, DateTime Modified, string? Sha1, UploadState State,
    string? AssetId, string? Error, string? AlbumId, string Source, bool Confirmed);

/// <summary>
/// Persistent queue for manual uploads.
/// </summary>
public sealed class UploadStore
{
    public const string SourceManual = "manual";

    private readonly string _connectionString;

    public UploadStore(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var c = Open();
        Exec(c, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS items (
                id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT UNIQUE, size INTEGER, modified TEXT, sha1 TEXT,
                state TEXT, asset_id TEXT, error TEXT, album_id TEXT, source TEXT, confirmed INTEGER, added TEXT, finished TEXT);
            CREATE INDEX IF NOT EXISTS ix_items_state ON items (state);
            """);
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        return c;
    }

    /// <summary>
    /// Adds files to the queue. A file already known with the same size and date is skipped
    /// (unless it failed before, then it is retried). Returns how many were queued.
    /// </summary>
    public int Enqueue(IEnumerable<string> files)
    {
        var added = 0;
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var path in files)
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                continue;
            var modified = info.LastWriteTimeUtc.ToString("o");
            using var check = c.CreateCommand();
            check.CommandText = "SELECT size, modified, state FROM items WHERE path = $p AND source = 'manual'";
            check.Parameters.AddWithValue("$p", path);
            using (var r = check.ExecuteReader())
            {
                if (r.Read() && r.GetInt64(0) == info.Length && r.GetString(1) == modified && r.GetString(2) != nameof(UploadState.Failed))
                    continue;
            }
            Exec(c, """
                INSERT INTO items (path, size, modified, sha1, state, asset_id, error, album_id, source, confirmed, added)
                VALUES ($p, $s, $m, NULL, 'Pending', NULL, NULL, $a, $src, $conf, $now)
                ON CONFLICT(path) DO UPDATE SET size = excluded.size, modified = excluded.modified, sha1 = NULL, state = 'Pending',
                    asset_id = NULL, error = NULL, album_id = excluded.album_id, source = excluded.source, confirmed = excluded.confirmed,
                    added = excluded.added, finished = NULL
                """,
                ("$p", path), ("$s", info.Length), ("$m", modified), ("$a", null), ("$src", SourceManual),
                ("$conf", 0), ("$now", DateTime.UtcNow.ToString("o")));
            added++;
        }
        tx.Commit();
        return added;
    }

    public List<UploadItem> Get(params UploadState[] states)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, path, size, modified, sha1, state, asset_id, error, album_id, source, confirmed FROM items WHERE source = 'manual'"
                          + (states.Length > 0 ? $" AND state IN ({string.Join(",", states.Select(s => $"'{s}'"))})" : "")
                          + " ORDER BY id";
        using var r = cmd.ExecuteReader();
        var result = new List<UploadItem>();
        while (r.Read())
        {
            result.Add(new UploadItem(
                r.GetInt64(0), r.GetString(1), r.GetInt64(2),
                DateTime.Parse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                r.IsDBNull(4) ? null : r.GetString(4), Enum.Parse<UploadState>(r.GetString(5)),
                r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8), r.GetString(9), r.GetInt64(10) == 1));
        }
        return result;
    }

    public void SetHash(long id, string sha1)
    {
        using var c = Open();
        Exec(c, "UPDATE items SET sha1 = $h WHERE id = $id", ("$h", sha1), ("$id", id));
    }

    public void SetState(long id, UploadState state, string? assetId = null, string? error = null)
    {
        using var c = Open();
        var final = state is UploadState.Done or UploadState.Duplicate or UploadState.Unsupported or UploadState.Failed;
        Exec(c, "UPDATE items SET state = $s, asset_id = COALESCE($a, asset_id), error = $e, finished = $f WHERE id = $id",
            ("$s", state.ToString()), ("$a", assetId), ("$e", error), ("$f", final ? DateTime.UtcNow.ToString("o") : null), ("$id", id));
    }

    /// <summary>Confirms waiting manual uploads (optionally into an album).</summary>
    public void Confirm(string? albumId)
    {
        using var c = Open();
        Exec(c, "UPDATE items SET confirmed = 1, album_id = COALESCE($a, album_id) WHERE confirmed = 0 AND state IN ('Pending', 'Ready')", ("$a", albumId));
    }

    /// <summary>Drops waiting (unconfirmed) items — "cancel" on the check screen.</summary>
    public void CancelUnconfirmed()
    {
        using var c = Open();
        Exec(c, "DELETE FROM items WHERE confirmed = 0 AND state IN ('Pending', 'Ready')");
    }

    public void RetryFailed()
    {
        using var c = Open();
        Exec(c, "UPDATE items SET state = 'Pending', error = NULL, finished = NULL WHERE state = 'Failed'");
    }

    public void ClearFinished()
    {
        using var c = Open();
        Exec(c, "DELETE FROM items WHERE state IN ('Done', 'Duplicate', 'Unsupported') AND source = 'manual'");
    }

    public void ResetInterrupted()
    {
        using var c = Open();
        Exec(c, "UPDATE items SET state = 'Ready' WHERE state = 'Uploading'");
    }

    private static void Exec(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }
}
