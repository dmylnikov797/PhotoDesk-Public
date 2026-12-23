using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoDesk.Core.Immich;

namespace PhotoDesk.Core.Library;

/// <summary>A timeline entry read from the local library.</summary>
public sealed record LibraryAsset(string Id, string LocalDateTime, bool IsVideo, bool IsFavorite, double Ratio, string? Thumbhash);

/// <summary>A change made in the app that still has to reach the server (made while offline).</summary>
public sealed record PendingOp(long Id, LibraryOp Op);

/// <summary>A user action on assets, applied locally and sent to Immich.</summary>
public sealed record LibraryOp(string Kind, string[] Ids, bool? Flag = null, string? Value = null)
{
    public const string Favorite = "favorite";       // Flag = is favorite
    public const string Visibility = "visibility";   // Value = timeline | archive
    public const string Trash = "trash";
    public const string Restore = "restore";
    public const string AlbumAdd = "album-add";      // Value = album id
    public const string AlbumRemove = "album-remove"; // Value = album id
    public const string Rating = "rating";           // Value = "1".."5", "-1" (rejected) or null (unrated)
    public const string AlbumCover = "album-cover";  // Value = album id, Ids = [the cover photo]

    public const int Rejected = -1;

    public int? RatingValue => int.TryParse(Value, out var r) ? r : null;
}

/// <summary>
/// Local SQLite copy of the user's Immich library (one file per user), filled by <see cref="SyncService"/>.
/// All methods are synchronous and thread-safe (a connection per call); call them off the UI thread.
/// </summary>
public sealed class LibraryDb
{
    private const int SchemaVersion = 1;

    private readonly string _connectionString;

    public LibraryDb(string path)
    {
        Path = path;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        EnsureSchema();
    }

    public string Path { get; }

    /// <summary>True once a full sync has completed at least once.</summary>
    public bool HasData => GetKv("sync_complete") == "1";

    public string? UserId
    {
        get => GetKv("user_id");
        set => SetKv("user_id", value ?? "");
    }

    internal SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void EnsureSchema()
    {
        using var c = Open();
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS assets (
                id TEXT PRIMARY KEY, owner_id TEXT, is_video INTEGER, local_date_time TEXT, is_favorite INTEGER,
                visibility TEXT, deleted_at TEXT, width INTEGER, height INTEGER, thumbhash TEXT,
                file_name TEXT, stack_id TEXT);
            CREATE INDEX IF NOT EXISTS ix_assets_time ON assets (local_date_time DESC);
            CREATE TABLE IF NOT EXISTS exif (asset_id TEXT PRIMARY KEY, json TEXT);
            CREATE TABLE IF NOT EXISTS albums (id TEXT PRIMARY KEY, name TEXT, thumbnail_asset_id TEXT, owner_id TEXT, updated_at TEXT);
            CREATE TABLE IF NOT EXISTS album_assets (album_id TEXT, asset_id TEXT, PRIMARY KEY (album_id, asset_id));
            CREATE INDEX IF NOT EXISTS ix_album_assets_asset ON album_assets (asset_id);
            CREATE TABLE IF NOT EXISTS people (id TEXT PRIMARY KEY, name TEXT, birth_date TEXT, is_hidden INTEGER, face_asset_id TEXT);
            CREATE TABLE IF NOT EXISTS faces (id TEXT PRIMARY KEY, asset_id TEXT, person_id TEXT);
            CREATE INDEX IF NOT EXISTS ix_faces_person ON faces (person_id);
            CREATE INDEX IF NOT EXISTS ix_faces_asset ON faces (asset_id);
            CREATE TABLE IF NOT EXISTS memories (id TEXT PRIMARY KEY, type TEXT, memory_at TEXT, show_at TEXT, hide_at TEXT, deleted_at TEXT, data TEXT);
            CREATE TABLE IF NOT EXISTS memory_assets (memory_id TEXT, asset_id TEXT, PRIMARY KEY (memory_id, asset_id));
            CREATE TABLE IF NOT EXISTS stacks (id TEXT PRIMARY KEY, primary_asset_id TEXT);
            CREATE TABLE IF NOT EXISTS pending_ops (id INTEGER PRIMARY KEY AUTOINCREMENT, json TEXT);
            """);
        if (GetKv(c, "schema") is null)
            SetKv(c, "schema", SchemaVersion.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Wipes all synced data (server asked for a full resync). Pending offline changes are kept.</summary>
    public void ClearSyncedData()
    {
        using var c = Open();
        Exec(c, """
            DELETE FROM assets; DELETE FROM exif; DELETE FROM albums; DELETE FROM album_assets; DELETE FROM people;
            DELETE FROM faces; DELETE FROM memories; DELETE FROM memory_assets; DELETE FROM stacks;
            DELETE FROM kv WHERE key = 'sync_complete';
            """);
    }

    // ---- Key/value ----

    public string? GetKv(string key)
    {
        using var c = Open();
        return GetKv(c, key);
    }

    public void SetKv(string key, string value)
    {
        using var c = Open();
        SetKv(c, key, value);
    }

    internal static string? GetKv(SqliteConnection c, string key) =>
        Scalar(c, "SELECT value FROM kv WHERE key = $k", ("$k", key)) as string;

    internal static void SetKv(SqliteConnection c, string key, string value) =>
        Exec(c, "INSERT INTO kv (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value", ("$k", key), ("$v", value));

    // ---- Timeline ----

    /// <summary>Assets for a timeline view, newest first; mirrors the server's /timeline filters.</summary>
    public List<LibraryAsset> QueryTimeline(TimelineQuery query)
    {
        var where = new List<string>
        {
            // Stacks: only the primary photo of a stack is shown in the timeline.
            "(a.stack_id IS NULL OR s.id IS NULL OR s.primary_asset_id = a.id)",
            query.IsTrashed ? "a.deleted_at IS NOT NULL" : "a.deleted_at IS NULL",
            query.Visibility is null ? "a.visibility IN ('timeline', 'archive')" : "a.visibility = $visibility",
        };
        if (query.AlbumId is null) where.Add("a.owner_id = $me");
        else where.Add("EXISTS (SELECT 1 FROM album_assets aa WHERE aa.album_id = $album AND aa.asset_id = a.id)");
        if (query.IsFavorite == true) where.Add("a.is_favorite = 1");
        if (query.PersonId is not null) where.Add("EXISTS (SELECT 1 FROM faces f WHERE f.asset_id = a.id AND f.person_id = $person)");

        var sql = $"""
            SELECT a.id, a.local_date_time, a.is_video, a.is_favorite, a.width, a.height, a.thumbhash
            FROM assets a LEFT JOIN stacks s ON s.id = a.stack_id
            WHERE {string.Join(" AND ", where)}
            ORDER BY a.local_date_time DESC
            """;

        using var c = Open();
        using var cmd = Command(c, sql,
            ("$visibility", query.Visibility), ("$me", GetKv(c, "user_id")), ("$album", query.AlbumId), ("$person", query.PersonId));
        using var r = cmd.ExecuteReader();
        var result = new List<LibraryAsset>();
        while (r.Read())
        {
            var w = r.IsDBNull(4) ? 0 : r.GetInt32(4);
            var h = r.IsDBNull(5) ? 0 : r.GetInt32(5);
            result.Add(new LibraryAsset(
                r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt64(2) == 1, r.GetInt64(3) == 1,
                w > 0 && h > 0 ? (double)w / h : 1.0, r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return result;
    }

    /// <summary>Ids of everything the user can browse (for thumbnail prefetch), newest first.</summary>
    public List<string> AllBrowsableAssetIds()
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT id FROM assets
            WHERE deleted_at IS NULL AND visibility IN ('timeline', 'archive')
            ORDER BY local_date_time DESC
            """);
        using var r = cmd.ExecuteReader();
        var ids = new List<string>();
        while (r.Read()) ids.Add(r.GetString(0));
        return ids;
    }

    // ---- Search ----

    // Visible, own, not trashed: the same base set as the main timeline.
    // Leading space: it is appended right after a SELECT list.
    private const string SearchBase = " " + """
        FROM assets a
        LEFT JOIN stacks s ON s.id = a.stack_id
        LEFT JOIN exif e ON e.asset_id = a.id
        WHERE (a.stack_id IS NULL OR s.id IS NULL OR s.primary_asset_id = a.id)
          AND a.deleted_at IS NULL AND a.visibility = 'timeline' AND a.owner_id = $me
        """;

    /// <summary>Metadata search over the local library, newest first.</summary>
    public List<LibraryAsset> Search(SearchFilter f)
    {
        var where = new List<string>();
        var args = new List<(string, object?)>();
        for (var i = 0; i < f.PersonIds.Count; i++)
        {
            where.Add($"EXISTS (SELECT 1 FROM faces f WHERE f.asset_id = a.id AND f.person_id = $p{i})");
            args.Add(($"$p{i}", f.PersonIds[i]));
        }
        if (f.From is { } from) { where.Add("a.local_date_time >= $from"); args.Add(("$from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))); }
        if (f.To is { } to) { where.Add("a.local_date_time < $to"); args.Add(("$to", to.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))); }
        AddJsonEquals(where, args, "country", f.Country);
        AddJsonEquals(where, args, "city", f.City);
        AddJsonEquals(where, args, "make", f.Make);
        AddJsonEquals(where, args, "model", f.Model);
        if (f.IsVideo is { } video) where.Add(video ? "a.is_video = 1" : "a.is_video = 0");
        if (f.FavoritesOnly) where.Add("a.is_favorite = 1");
        if (f.MinRating is { } rating) { where.Add("json_extract(e.json, '$.rating') >= $rating"); args.Add(("$rating", rating)); }
        if (f.RejectedOnly) where.Add("json_extract(e.json, '$.rating') = -1");
        if (f.NotInAlbum) where.Add("NOT EXISTS (SELECT 1 FROM album_assets aa WHERE aa.asset_id = a.id)");
        if (f.AlbumId is not null) { where.Add("EXISTS (SELECT 1 FROM album_assets aa WHERE aa.asset_id = a.id AND aa.album_id = $album)"); args.Add(("$album", f.AlbumId)); }

        var sql = "SELECT a.id, a.local_date_time, a.is_video, a.is_favorite, a.width, a.height, a.thumbhash "
                  + SearchBase + string.Concat(where.Select(w => " AND " + w)) + " ORDER BY a.local_date_time DESC";
        using var c = Open();
        args.Add(("$me", GetKv(c, "user_id")));
        return ReadAssets(c, sql, args.ToArray());
    }

    /// <summary>Assets by id, in the given order (e.g. smart-search relevance or a map area).</summary>
    public List<LibraryAsset> GetAssets(IReadOnlyList<string> ids)
    {
        using var c = Open();
        var found = new Dictionary<string, LibraryAsset>();
        foreach (var chunk in ids.Chunk(500))
        {
            var names = chunk.Select((_, i) => "$i" + i).ToArray();
            var sql = $"SELECT a.id, a.local_date_time, a.is_video, a.is_favorite, a.width, a.height, a.thumbhash FROM assets a WHERE a.id IN ({string.Join(",", names)})";
            foreach (var asset in ReadAssets(c, sql, chunk.Select((id, i) => (names[i], (object?)id)).ToArray()))
                found[asset.Id] = asset;
        }
        return ids.Where(found.ContainsKey).Select(id => found[id]).ToList();
    }

    /// <summary>Rating per asset (1–5, -1 = rejected; missing = unrated).</summary>
    public Dictionary<string, int> GetRatings(IReadOnlyList<string> ids)
    {
        using var c = Open();
        var result = new Dictionary<string, int>();
        foreach (var chunk in ids.Chunk(500))
        {
            var names = chunk.Select((_, i) => "$i" + i).ToArray();
            using var cmd = Command(c,
                $"SELECT asset_id, json_extract(json, '$.rating') FROM exif WHERE asset_id IN ({string.Join(",", names)}) AND json_extract(json, '$.rating') IS NOT NULL",
                chunk.Select((id, i) => (names[i], (object?)id)).ToArray());
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result[r.GetString(0)] = r.GetInt32(1);
        }
        return result;
    }

    /// <summary>Every rated asset of the library (1–5, -1 = rejected), for the stars on the photo tiles.</summary>
    public Dictionary<string, int> GetAllRatings()
    {
        using var c = Open();
        using var cmd = Command(c, "SELECT asset_id, json_extract(json, '$.rating') FROM exif WHERE json_extract(json, '$.rating') IS NOT NULL");
        using var r = cmd.ExecuteReader();
        var result = new Dictionary<string, int>();
        while (r.Read())
            result[r.GetString(0)] = r.GetInt32(1);
        return result;
    }

    /// <summary>Named people ordered by how many photos they appear in.</summary>
    public List<PersonSummary> GetPeopleSummary(int limit, bool timelinePhotosOnly = false)
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT p.id, p.name, COUNT(DISTINCT f.asset_id) AS cnt, p.birth_date
            FROM people p JOIN faces f ON f.person_id = p.id JOIN assets a ON a.id = f.asset_id
            WHERE p.is_hidden = 0 AND p.name IS NOT NULL AND p.name <> '' AND a.deleted_at IS NULL
              AND ($timelinePhotosOnly = 0 OR (a.is_video = 0 AND a.visibility = 'timeline'))
            GROUP BY p.id ORDER BY cnt DESC, p.name, p.id LIMIT $limit
            """, ("$limit", limit), ("$timelinePhotosOnly", timelinePhotosOnly ? 1 : 0));
        using var r = cmd.ExecuteReader();
        var result = new List<PersonSummary>();
        while (r.Read())
            result.Add(new PersonSummary(r.GetString(0), r.GetString(1), r.GetInt32(2),
                r.IsDBNull(3) || !DateOnly.TryParse(r.GetString(3)[..Math.Min(10, r.GetString(3).Length)], CultureInfo.InvariantCulture, out var d) ? null : d));
        return result;
    }

    /// <summary>Every person (hidden ones too) with how many photos and which years they appear in.</summary>
    public List<PersonInfo> GetPeopleOverview()
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT p.id, COALESCE(p.name, ''), p.birth_date, p.is_hidden, COUNT(DISTINCT a.id),
                   MIN(substr(a.local_date_time, 1, 4)), MAX(substr(a.local_date_time, 1, 4))
            FROM people p
            LEFT JOIN faces f ON f.person_id = p.id
            LEFT JOIN assets a ON a.id = f.asset_id AND a.deleted_at IS NULL
            GROUP BY p.id
            """);
        using var r = cmd.ExecuteReader();
        var result = new List<PersonInfo>();
        while (r.Read())
        {
            DateOnly? birth = r.IsDBNull(2) || !DateOnly.TryParse(r.GetString(2)[..Math.Min(10, r.GetString(2).Length)], CultureInfo.InvariantCulture, out var d) ? null : d;
            result.Add(new PersonInfo(r.GetString(0), r.GetString(1), birth, r.GetInt64(3) == 1, r.GetInt32(4),
                r.IsDBNull(5) ? null : int.Parse(r.GetString(5), CultureInfo.InvariantCulture),
                r.IsDBNull(6) ? null : int.Parse(r.GetString(6), CultureInfo.InvariantCulture)));
        }
        return result;
    }

    /// <summary>Cities with the most photos, each with a cover photo.</summary>
    public List<PlaceSummary> GetPlaces(int limit)
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT json_extract(e.json, '$.country'), json_extract(e.json, '$.city') AS city, COUNT(*) AS cnt, MAX(a.id)
            """ + SearchBase + """
             AND city IS NOT NULL AND city <> ''
            GROUP BY city ORDER BY cnt DESC LIMIT $limit
            """, ("$me", GetKv(c, "user_id")), ("$limit", limit));
        using var r = cmd.ExecuteReader();
        var result = new List<PlaceSummary>();
        while (r.Read())
            result.Add(new PlaceSummary(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3)));
        return result;
    }

    /// <summary>Distinct values of an EXIF field (country, city, make, model) for filter pickers.</summary>
    public List<string> GetDistinct(string field, string? whereField = null, string? whereValue = null)
    {
        if (field is not ("country" or "city" or "make" or "model"))
            throw new ArgumentOutOfRangeException(nameof(field));
        var extra = "";
        if (whereField is "country" or "make" && whereValue is not null)
            extra = $" AND json_extract(e.json, '$.{whereField}') = $w";
        using var c = Open();
        using var cmd = Command(c, $"""
            SELECT DISTINCT json_extract(e.json, '$.{field}') AS v
            """ + SearchBase + extra + " AND v IS NOT NULL AND v <> '' ORDER BY v",
            ("$me", GetKv(c, "user_id")), ("$w", whereValue));
        using var r = cmd.ExecuteReader();
        var result = new List<string>();
        while (r.Read()) result.Add(r.GetString(0));
        return result;
    }

    /// <summary>People, places and albums whose name contains <paramref name="text"/>.</summary>
    public List<Suggestion> Suggest(string text, int perKind = 4)
    {
        // Matching is done in .NET: SQLite's LIKE ignores case only for ASCII, not for Cyrillic.
        text = text.Trim();
        bool Matches(string? s) => s is not null && s.Contains(text, StringComparison.CurrentCultureIgnoreCase);

        var result = new List<Suggestion>();
        foreach (var p in GetPeopleSummary(5000).Where(p => Matches(p.Name)).Take(perKind))
            result.Add(new Suggestion(SuggestionKind.Person, p.Id, p.Name, Ru.Photos(p.PhotoCount)));
        foreach (var p in GetPlaces(5000).Where(p => Matches(p.City) || Matches(p.Country)).Take(perKind))
            result.Add(new Suggestion(SuggestionKind.Place, p.City, p.City, p.Country));
        foreach (var a in GetAlbums().Where(a => Matches(a.AlbumName)).OrderBy(a => a.AlbumName).Take(perKind))
            result.Add(new Suggestion(SuggestionKind.Album, a.Id, a.AlbumName, Lang.T("альбом")));
        return result;
    }

    /// <summary>Every photo with GPS coordinates, for the map.</summary>
    public List<MapPoint> GetMapPoints()
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT a.id, json_extract(e.json, '$.latitude') AS lat, json_extract(e.json, '$.longitude') AS lon
            """ + SearchBase + " AND lat IS NOT NULL AND lon IS NOT NULL AND NOT (lat = 0 AND lon = 0)",
            ("$me", GetKv(c, "user_id")));
        using var r = cmd.ExecuteReader();
        var result = new List<MapPoint>();
        while (r.Read()) result.Add(new MapPoint(r.GetString(0), r.GetDouble(1), r.GetDouble(2)));
        return result;
    }

    private static void AddJsonEquals(List<string> where, List<(string, object?)> args, string field, string? value)
    {
        if (value is null)
            return;
        where.Add($"json_extract(e.json, '$.{field}') = ${field}");
        args.Add(("$" + field, value));
    }

    private static List<LibraryAsset> ReadAssets(SqliteConnection c, string sql, (string, object?)[] args)
    {
        using var cmd = Command(c, sql, args);
        using var r = cmd.ExecuteReader();
        var result = new List<LibraryAsset>();
        while (r.Read())
        {
            var w = r.IsDBNull(4) ? 0 : r.GetInt32(4);
            var h = r.IsDBNull(5) ? 0 : r.GetInt32(5);
            result.Add(new LibraryAsset(
                r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1), r.GetInt64(2) == 1, r.GetInt64(3) == 1,
                w > 0 && h > 0 ? (double)w / h : 1.0, r.IsDBNull(6) ? null : r.GetString(6)));
        }
        return result;
    }

    // ---- Albums, people, memories ----

    public List<AlbumDto> GetAlbums()
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT al.id, al.name, al.thumbnail_asset_id, al.owner_id, al.updated_at,
                   (SELECT COUNT(*) FROM album_assets aa JOIN assets a ON a.id = aa.asset_id
                    WHERE aa.album_id = al.id AND a.deleted_at IS NULL) AS cnt,
                   (SELECT MAX(a.local_date_time) FROM album_assets aa JOIN assets a ON a.id = aa.asset_id
                    WHERE aa.album_id = al.id) AS last
            FROM albums al
            """);
        using var r = cmd.ExecuteReader();
        var me = GetKv(c, "user_id");
        var result = new List<AlbumDto>();
        while (r.Read())
        {
            result.Add(new AlbumDto
            {
                Id = r.GetString(0),
                AlbumName = r.IsDBNull(1) ? "" : r.GetString(1),
                AlbumThumbnailAssetId = r.IsDBNull(2) ? null : r.GetString(2),
                Shared = !r.IsDBNull(3) && r.GetString(3) != me,
                UpdatedAt = ParseDate(r.IsDBNull(4) ? null : r.GetString(4)),
                AssetCount = r.GetInt32(5),
                LastModifiedAssetTimestamp = ParseDate(r.IsDBNull(6) ? null : r.GetString(6)),
            });
        }
        return result;
    }

    public List<PersonDto> GetPeople()
    {
        using var c = Open();
        using var cmd = Command(c, "SELECT id, name, birth_date, is_hidden FROM people");
        using var r = cmd.ExecuteReader();
        var result = new List<PersonDto>();
        while (r.Read())
        {
            result.Add(new PersonDto
            {
                Id = r.GetString(0),
                Name = r.IsDBNull(1) ? "" : r.GetString(1),
                BirthDate = r.IsDBNull(2) || !DateOnly.TryParse(r.GetString(2)[..Math.Min(10, r.GetString(2).Length)], CultureInfo.InvariantCulture, out var d) ? null : d,
                IsHidden = r.GetInt64(3) == 1,
            });
        }
        return result;
    }

    /// <summary>"On this day" memories currently on display (show_at ≤ now &lt; hide_at), like GET /memories?for=today.</summary>
    public List<MemoryDto> GetOnThisDay(DateTime nowUtc)
    {
        using var c = Open();
        var now = nowUtc.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        var memories = new List<MemoryDto>();
        using (var cmd = Command(c, """
            SELECT id, memory_at, data FROM memories
            WHERE type = 'on_this_day' AND deleted_at IS NULL
              AND (show_at IS NULL OR show_at <= $now) AND (hide_at IS NULL OR hide_at > $now)
            """, ("$now", now)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                int? year = null;
                if (!r.IsDBNull(2))
                {
                    using var doc = JsonDocument.Parse(r.GetString(2));
                    if (doc.RootElement.TryGetProperty("year", out var y) && y.TryGetInt32(out var yy)) year = yy;
                }
                memories.Add(new MemoryDto { Id = r.GetString(0), MemoryAt = ParseDate(r.IsDBNull(1) ? null : r.GetString(1)), Data = new MemoryDataDto { Year = year } });
            }
        }

        foreach (var m in memories)
        {
            using var cmd = Command(c, """
                SELECT a.id, a.is_video, a.is_favorite, a.local_date_time FROM memory_assets ma JOIN assets a ON a.id = ma.asset_id
                WHERE ma.memory_id = $m AND a.deleted_at IS NULL ORDER BY a.local_date_time
                """, ("$m", m.Id));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                m.Assets.Add(new AssetDto
                {
                    Id = r.GetString(0),
                    Type = r.GetInt64(1) == 1 ? "VIDEO" : "IMAGE",
                    IsFavorite = r.GetInt64(2) == 1,
                    LocalDateTime = ParseDate(r.IsDBNull(3) ? null : r.GetString(3)),
                });
            }
        }
        return memories;
    }

    /// <summary>Asset details for the viewer's info panel when the server is not reachable.</summary>
    public AssetDetailDto? GetAssetDetail(string id)
    {
        using var c = Open();
        AssetDetailDto detail;
        using (var cmd = Command(c, "SELECT file_name, local_date_time, is_favorite, visibility, width, height, is_video FROM assets WHERE id = $id", ("$id", id)))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read())
                return null;
            detail = new AssetDetailDto
            {
                Id = id,
                OriginalFileName = r.IsDBNull(0) ? "" : r.GetString(0),
                LocalDateTime = ParseDate(r.IsDBNull(1) ? null : r.GetString(1)),
                IsFavorite = r.GetInt64(2) == 1,
                Visibility = r.IsDBNull(3) ? null : r.GetString(3),
                Width = r.IsDBNull(4) ? null : r.GetInt32(4),
                Height = r.IsDBNull(5) ? null : r.GetInt32(5),
                Type = r.GetInt64(6) == 1 ? "VIDEO" : "IMAGE",
            };
        }

        if (Scalar(c, "SELECT json FROM exif WHERE asset_id = $id", ("$id", id)) is string exifJson)
            detail.ExifInfo = JsonSerializer.Deserialize<ExifDto>(exifJson, SyncService.Json);

        detail.People.AddRange(GetAssetPeople(c, id));
        return detail;
    }

    public List<PersonDto> GetAssetPeople(string id)
    {
        using var c = Open();
        return GetAssetPeople(c, id);
    }

    private static List<PersonDto> GetAssetPeople(SqliteConnection c, string id)
    {
        using var cmd = Command(c, """
            SELECT DISTINCT p.id, p.name, p.birth_date FROM faces f JOIN people p ON p.id = f.person_id
            WHERE f.asset_id = $id AND p.is_hidden = 0
            ORDER BY p.name COLLATE NOCASE, p.id
            """, ("$id", id));
        using var r = cmd.ExecuteReader();
        var people = new List<PersonDto>();
        while (r.Read())
        {
            var birth = r.IsDBNull(2) ? "" : r.GetString(2);
            people.Add(new PersonDto
            {
                Id = r.GetString(0),
                Name = r.IsDBNull(1) ? "" : r.GetString(1),
                BirthDate = DateOnly.TryParseExact(birth.AsSpan(0, Math.Min(10, birth.Length)), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            });
        }
        return people;
    }

    // ---- Local changes and the offline queue ----

    /// <summary>Applies a user action to the local copy so the UI reflects it immediately.</summary>
    /// <summary>Albums that contain the asset (comments in Immich live in albums).</summary>
    public List<(string Id, string Name)> GetAlbumsOfAsset(string assetId)
    {
        using var c = Open();
        using var cmd = Command(c, """
            SELECT al.id, al.name FROM album_assets aa JOIN albums al ON al.id = aa.album_id
            WHERE aa.asset_id = $id ORDER BY al.name
            """, ("$id", assetId));
        using var r = cmd.ExecuteReader();
        var result = new List<(string, string)>();
        while (r.Read()) result.Add((r.GetString(0), r.IsDBNull(1) ? "" : r.GetString(1)));
        return result;
    }

    /// <summary>A new date taken: the timeline position (local wall time) and the EXIF date (UTC).</summary>
    public void SetDateTaken(string assetId, DateTimeOffset taken)
    {
        using var c = Open();
        using (var cmd = Command(c, "UPDATE assets SET local_date_time = $l WHERE id = $id",
                   ("$l", taken.DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)), ("$id", assetId)))
            cmd.ExecuteNonQuery();
        using (var cmd = Command(c, "UPDATE exif SET json = json_set(json, '$.dateTimeOriginal', $u) WHERE asset_id = $id",
                   ("$u", taken.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)), ("$id", assetId)))
            cmd.ExecuteNonQuery();
    }

    public void SetDescription(string assetId, string description)
    {
        using var c = Open();
        using var cmd = Command(c, "UPDATE exif SET json = json_set(json, '$.description', $d) WHERE asset_id = $id",
            ("$d", description), ("$id", assetId));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores a birth date changed in the app (the server already has it; sync would bring it later too).</summary>
    public void SetBirthDate(string personId, DateOnly? date)
    {
        using var c = Open();
        using var cmd = Command(c, "UPDATE people SET birth_date = $d WHERE id = $id",
            ("$d", date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$id", personId));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Stores a name and birth date changed in the app (the server already has them).</summary>
    public void UpdatePerson(string personId, string name, DateOnly? date)
    {
        using var c = Open();
        using var cmd = Command(c, "UPDATE people SET name = $n, birth_date = $d WHERE id = $id",
            ("$n", name), ("$d", date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("$id", personId));
        cmd.ExecuteNonQuery();
    }

    public void ApplyLocally(LibraryOp op)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        foreach (var id in op.Ids)
        {
            switch (op.Kind)
            {
                case LibraryOp.Favorite:
                    Exec(c, "UPDATE assets SET is_favorite = $f WHERE id = $id", ("$f", op.Flag == true ? 1 : 0), ("$id", id));
                    break;
                case LibraryOp.Visibility:
                    Exec(c, "UPDATE assets SET visibility = $v WHERE id = $id", ("$v", op.Value), ("$id", id));
                    break;
                case LibraryOp.Trash:
                    Exec(c, "UPDATE assets SET deleted_at = $now WHERE id = $id", ("$now", now), ("$id", id));
                    break;
                case LibraryOp.Restore:
                    Exec(c, "UPDATE assets SET deleted_at = NULL WHERE id = $id", ("$id", id));
                    break;
                case LibraryOp.AlbumAdd:
                    Exec(c, "INSERT OR IGNORE INTO album_assets (album_id, asset_id) VALUES ($a, $id)", ("$a", op.Value), ("$id", id));
                    break;
                case LibraryOp.AlbumRemove:
                    Exec(c, "DELETE FROM album_assets WHERE album_id = $a AND asset_id = $id", ("$a", op.Value), ("$id", id));
                    break;
                case LibraryOp.AlbumCover:
                    Exec(c, "UPDATE albums SET thumbnail_asset_id = $id WHERE id = $a", ("$id", id), ("$a", op.Value));
                    break;
                case LibraryOp.Rating:
                    // The rating lives in the EXIF record (as the sync delivers it).
                    Exec(c, "INSERT OR IGNORE INTO exif (asset_id, json) VALUES ($id, '{}')", ("$id", id));
                    Exec(c, "UPDATE exif SET json = json_set(json, '$.rating', $r) WHERE asset_id = $id", ("$r", op.RatingValue), ("$id", id));
                    break;
            }
        }
        tx.Commit();
    }

    public void EnqueuePending(LibraryOp op)
    {
        using var c = Open();
        Exec(c, "INSERT INTO pending_ops (json) VALUES ($j)", ("$j", JsonSerializer.Serialize(op)));
    }

    public List<PendingOp> GetPending()
    {
        using var c = Open();
        using var cmd = Command(c, "SELECT id, json FROM pending_ops ORDER BY id");
        using var r = cmd.ExecuteReader();
        var result = new List<PendingOp>();
        while (r.Read())
        {
            if (JsonSerializer.Deserialize<LibraryOp>(r.GetString(1)) is { } op)
                result.Add(new PendingOp(r.GetInt64(0), op));
        }
        return result;
    }

    public void RemovePending(long id)
    {
        using var c = Open();
        Exec(c, "DELETE FROM pending_ops WHERE id = $id", ("$id", id));
    }

    // ---- Helpers ----

    internal static SqliteCommand Command(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    internal static void Exec(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(c, sql, args);
        cmd.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection c, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = Command(c, sql, args);
        var value = cmd.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    public static DateTime? ParseDatePublic(string? s) => ParseDate(s);

    internal static DateTime? ParseDate(string? s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}
