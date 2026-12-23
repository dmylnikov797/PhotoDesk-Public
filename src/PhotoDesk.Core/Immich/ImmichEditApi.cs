using System.Globalization;

namespace PhotoDesk.Core.Immich;

/// <summary>Calls for downloading assets and managing their metadata and associations.</summary>
public static class ImmichEditApi
{
    /// <summary>The original file; with <paramref name="edited"/> Immich applies its crop/rotate edits first.</summary>
    public static async Task<byte[]> DownloadOriginalBytesAsync(this ImmichClient client, string id, bool edited, CancellationToken ct)
    {
        using var resp = await client.GetStreamingAsync($"assets/{id}/original?edited={(edited ? "true" : "false")}", ct).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Keeps a new copy in the same albums with the same favorite flag.</summary>
    public static Task CopyAlbumsAndFavoriteAsync(this ImmichClient client, string sourceId, string targetId, CancellationToken ct) =>
        client.PutJsonAsync("assets/copy", new { sourceId, targetId, albums = true, favorite = true, stack = false, sharedLinks = false, sidecar = false }, ct);

    /// <summary>Date taken, place, description and rating — so the new asset sits where the old one did.</summary>
    public static Task SetMetadataAsync(this ImmichClient client, string id, DateTime? taken, double? latitude, double? longitude,
        string? description, int? rating, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>();
        if (taken is { } t)
            body["dateTimeOriginal"] = t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        if (latitude is { } lat && longitude is { } lon)
        {
            body["latitude"] = lat;
            body["longitude"] = lon;
        }
        if (!string.IsNullOrEmpty(description))
            body["description"] = description;
        if (rating is { } r and (>= 1 or -1))
            body["rating"] = r;
        return body.Count == 0 ? Task.CompletedTask : client.PutJsonAsync($"assets/{id}", body, ct);
    }

    /// <summary>
    /// The date taken, with its UTC offset: Immich keeps the wall-clock time the user typed and files the photo there.
    /// </summary>
    public static Task SetDateTakenAsync(this ImmichClient client, string id, DateTimeOffset taken, CancellationToken ct) =>
        client.PutJsonAsync($"assets/{id}", new { dateTimeOriginal = taken.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture) }, ct);

    /// <summary>A stack: the first asset is shown, the others are tucked behind it.</summary>
    public static async Task CreateStackAsync(this ImmichClient client, IReadOnlyList<string> assetIds, CancellationToken ct)
    {
        using var _ = await client.PostJsonAsync("stacks", new { assetIds }, ct).ConfigureAwait(false);
    }
}
