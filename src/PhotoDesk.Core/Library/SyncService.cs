using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using PhotoDesk.Core.Immich;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Core.Library;

public sealed record SyncResult(int Changes);

/// <summary>
/// Keeps <see cref="LibraryDb"/> in step with the server using Immich's /sync/stream protocol
/// (the one the mobile app uses): the server streams everything changed since the last
/// acknowledged checkpoint, the client stores it and acknowledges.
/// </summary>
public sealed class SyncService(LibraryDb db)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const int BatchSize = 2000;

    // Versions accepted by Immich 3.3.1. When the server deprecates one it answers 400 with the
    // replacement name; RunAsync then switches automatically (Apply matches records by base name).
    private readonly List<string> _types =
    [
        "AssetsV2", "AssetExifsV1", "StacksV1",
        "AlbumsV2", "AlbumToAssetsV1", "AlbumAssetsV2", "AlbumAssetExifsV1",
        "PeopleV1", "AssetFacesV3",
        "MemoriesV2", "MemoryToAssetsV2",
    ];

    private static readonly Regex DeprecatedType = new(@"SyncRequestType\.(\w+) is deprecated, use SyncRequestType\.(\w+)");
    private static readonly Regex VersionSuffix = new(@"V\d+$");

    /// <param name="progress">Number of records processed so far.</param>
    public async Task<SyncResult> RunAsync(ImmichClient client, IProgress<int>? progress, CancellationToken ct)
    {
        for (var upgrades = 0; ; upgrades++)
        {
            try
            {
                return await RunOnceAsync(client, progress, ct).ConfigureAwait(false);
            }
            catch (ImmichApiException ex) when (upgrades < 10 && DeprecatedType.Match(ex.Message) is { Success: true } m
                                                && _types.IndexOf(m.Groups[1].Value) is var i and >= 0)
            {
                _types[i] = m.Groups[2].Value;
            }
        }
    }

    private async Task<SyncResult> RunOnceAsync(ImmichClient client, IProgress<int>? progress, CancellationToken ct)
    {
        var reset = !db.HasData && db.GetKv("sync_started") is null;
        db.SetKv("sync_started", "1");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var changes = 0;
            var lines = 0;
            var needsReset = false;
            var acks = new Dictionary<string, string>();

            var connection = db.Open();
            var tx = connection.BeginTransaction();
            try
            {
                await foreach (var line in client.StreamSyncAsync(_types, reset, ct).ConfigureAwait(false))
                {
                    if (line.Type == "SyncResetV1")
                    {
                        needsReset = true;
                        break;
                    }

                    if (Apply(connection, line))
                        changes++;
                    if (line.Ack.Length > 0)
                        acks[line.Type] = line.Ack;

                    if (++lines % BatchSize == 0)
                    {
                        // Persist, then acknowledge: an interrupted sync resumes from here.
                        tx.Commit();
                        tx.Dispose();
                        await AckAsync(client, acks, ct).ConfigureAwait(false);
                        tx = connection.BeginTransaction();
                        progress?.Report(changes);
                    }
                }
                tx.Commit();
            }
            finally
            {
                tx.Dispose();
                connection.Dispose();
            }

            if (needsReset)
            {
                // The server can no longer send a delta (e.g. checkpoints expired): start over.
                db.ClearSyncedData();
                reset = true;
                continue;
            }

            await AckAsync(client, acks, ct).ConfigureAwait(false);
            db.SetKv("sync_complete", "1");
            db.SetKv("last_sync", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            progress?.Report(changes);
            return new SyncResult(changes);
        }
        throw new InvalidOperationException(T("Сервер повторно запросил полную синхронизацию."));
    }

    private static async Task AckAsync(ImmichClient client, Dictionary<string, string> acks, CancellationToken ct)
    {
        if (acks.Count == 0)
            return;
        await client.AckSyncAsync(acks.Values.ToList(), ct).ConfigureAwait(false);
        acks.Clear();
    }

    /// <returns>True when the line changed data (not just a checkpoint).</returns>
    private static bool Apply(SqliteConnection c, SyncLine line)
    {
        var d = line.Data;
        // Match by name without the version ("AssetV2" → "Asset"): newer versions only add fields.
        switch (VersionSuffix.Replace(line.Type, ""))
        {
            case "Asset" or "AlbumAssetCreate" or "AlbumAssetUpdate" or "AlbumAssetBackfill":
                LibraryDb.Exec(c, """
                    INSERT INTO assets (id, owner_id, is_video, local_date_time, is_favorite, visibility, deleted_at, width, height, thumbhash, file_name, stack_id)
                    VALUES ($id, $owner, $video, $time, $fav, $vis, $deleted, $w, $h, $hash, $name, $stack)
                    ON CONFLICT(id) DO UPDATE SET owner_id = excluded.owner_id, is_video = excluded.is_video,
                        local_date_time = excluded.local_date_time, is_favorite = excluded.is_favorite, visibility = excluded.visibility,
                        deleted_at = excluded.deleted_at, width = excluded.width, height = excluded.height, thumbhash = excluded.thumbhash,
                        file_name = excluded.file_name, stack_id = excluded.stack_id
                    """,
                    ("$id", Str(d, "id")), ("$owner", Str(d, "ownerId")), ("$video", Str(d, "type") == "VIDEO" ? 1 : 0),
                    ("$time", Time(Str(d, "localDateTime") ?? Str(d, "fileCreatedAt"))), ("$fav", Bool(d, "isFavorite") ? 1 : 0),
                    ("$vis", Str(d, "visibility") ?? "timeline"), ("$deleted", Str(d, "deletedAt")),
                    ("$w", Int(d, "width")), ("$h", Int(d, "height")), ("$hash", Str(d, "thumbhash")),
                    ("$name", Str(d, "originalFileName")), ("$stack", Str(d, "stackId")));
                return true;

            case "AssetDelete":
                var assetId = Str(d, "assetId");
                LibraryDb.Exec(c, "DELETE FROM assets WHERE id = $id; DELETE FROM exif WHERE asset_id = $id; DELETE FROM album_assets WHERE asset_id = $id;", ("$id", assetId));
                return true;

            case "AssetExif" or "AlbumAssetExifCreate" or "AlbumAssetExifUpdate" or "AlbumAssetExifBackfill":
                LibraryDb.Exec(c, "INSERT INTO exif (asset_id, json) VALUES ($id, $json) ON CONFLICT(asset_id) DO UPDATE SET json = excluded.json",
                    ("$id", Str(d, "assetId")), ("$json", d.GetRawText()));
                return true;

            case "Stack":
                LibraryDb.Exec(c, "INSERT INTO stacks (id, primary_asset_id) VALUES ($id, $p) ON CONFLICT(id) DO UPDATE SET primary_asset_id = excluded.primary_asset_id",
                    ("$id", Str(d, "id")), ("$p", Str(d, "primaryAssetId")));
                return true;

            case "StackDelete":
                LibraryDb.Exec(c, "DELETE FROM stacks WHERE id = $id", ("$id", Str(d, "stackId")));
                return true;

            case "Album":
                LibraryDb.Exec(c, """
                    INSERT INTO albums (id, name, thumbnail_asset_id, owner_id, updated_at) VALUES ($id, $name, $thumb, $owner, $updated)
                    ON CONFLICT(id) DO UPDATE SET name = excluded.name, thumbnail_asset_id = excluded.thumbnail_asset_id,
                        owner_id = COALESCE(excluded.owner_id, albums.owner_id), updated_at = excluded.updated_at
                    """,
                    ("$id", Str(d, "id")), ("$name", Str(d, "name")), ("$thumb", Str(d, "thumbnailAssetId")),
                    ("$owner", Str(d, "ownerId")), ("$updated", Str(d, "updatedAt")));
                return true;

            case "AlbumDelete":
                LibraryDb.Exec(c, "DELETE FROM albums WHERE id = $id; DELETE FROM album_assets WHERE album_id = $id;", ("$id", Str(d, "albumId")));
                return true;

            case "AlbumToAsset" or "AlbumToAssetBackfill":
                LibraryDb.Exec(c, "INSERT OR IGNORE INTO album_assets (album_id, asset_id) VALUES ($a, $id)",
                    ("$a", Str(d, "albumId")), ("$id", Str(d, "assetId")));
                return true;

            case "AlbumToAssetDelete":
                LibraryDb.Exec(c, "DELETE FROM album_assets WHERE album_id = $a AND asset_id = $id",
                    ("$a", Str(d, "albumId")), ("$id", Str(d, "assetId")));
                return true;

            case "Person":
                LibraryDb.Exec(c, """
                    INSERT INTO people (id, name, birth_date, is_hidden, face_asset_id) VALUES ($id, $name, $birth, $hidden, $face)
                    ON CONFLICT(id) DO UPDATE SET name = excluded.name, birth_date = excluded.birth_date,
                        is_hidden = excluded.is_hidden, face_asset_id = excluded.face_asset_id
                    """,
                    ("$id", Str(d, "id")), ("$name", Str(d, "name")), ("$birth", Str(d, "birthDate")),
                    ("$hidden", Bool(d, "isHidden") ? 1 : 0), ("$face", Str(d, "faceAssetId")));
                return true;

            case "PersonDelete":
                LibraryDb.Exec(c, "DELETE FROM people WHERE id = $id", ("$id", Str(d, "personId")));
                return true;

            case "AssetFace":
                if (Str(d, "deletedAt") is not null || IsFalse(d, "isVisible"))
                {
                    LibraryDb.Exec(c, "DELETE FROM faces WHERE id = $id", ("$id", Str(d, "id")));
                    return true;
                }
                LibraryDb.Exec(c, """
                    INSERT INTO faces (id, asset_id, person_id) VALUES ($id, $asset, $person)
                    ON CONFLICT(id) DO UPDATE SET asset_id = excluded.asset_id, person_id = excluded.person_id
                    """,
                    ("$id", Str(d, "id")), ("$asset", Str(d, "assetId")), ("$person", Str(d, "personId")));
                return true;

            case "AssetFaceDelete":
                LibraryDb.Exec(c, "DELETE FROM faces WHERE id = $id", ("$id", Str(d, "assetFaceId")));
                return true;

            case "Memory":
                LibraryDb.Exec(c, """
                    INSERT INTO memories (id, type, memory_at, show_at, hide_at, deleted_at, data) VALUES ($id, $type, $at, $show, $hide, $deleted, $data)
                    ON CONFLICT(id) DO UPDATE SET type = excluded.type, memory_at = excluded.memory_at, show_at = excluded.show_at,
                        hide_at = excluded.hide_at, deleted_at = excluded.deleted_at, data = excluded.data
                    """,
                    ("$id", Str(d, "id")), ("$type", Str(d, "type")), ("$at", Time(Str(d, "memoryAt"))),
                    ("$show", Time(Str(d, "showAt"))), ("$hide", Time(Str(d, "hideAt"))), ("$deleted", Str(d, "deletedAt")),
                    ("$data", d.TryGetProperty("data", out var data) ? data.GetRawText() : null));
                return true;

            case "MemoryDelete":
                LibraryDb.Exec(c, "DELETE FROM memories WHERE id = $id; DELETE FROM memory_assets WHERE memory_id = $id;", ("$id", Str(d, "memoryId")));
                return true;

            case "MemoryToAsset":
                LibraryDb.Exec(c, "INSERT OR IGNORE INTO memory_assets (memory_id, asset_id) VALUES ($m, $a)",
                    ("$m", Str(d, "memoryId")), ("$a", Str(d, "assetId")));
                return true;

            case "MemoryToAssetDelete":
                LibraryDb.Exec(c, "DELETE FROM memory_assets WHERE memory_id = $m AND asset_id = $a",
                    ("$m", Str(d, "memoryId")), ("$a", Str(d, "assetId")));
                return true;

            default:
                // SyncAckV1 / SyncCompleteV1 checkpoints and types we don't store.
                return false;
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static bool IsFalse(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.False;

    /// <summary>Normalizes timestamps so they sort correctly as text.</summary>
    private static string? Time(string? s) =>
        LibraryDb.ParseDate(s)?.ToString("yyyy-MM-ddTHH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) ?? s;
}
