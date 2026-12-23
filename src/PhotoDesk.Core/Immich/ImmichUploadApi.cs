using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace PhotoDesk.Core.Immich;

/// <summary>Result of the server's pre-upload duplicate check for one file.</summary>
public sealed record UploadCheck(string ClientId, bool Accept, string? Reason, string? ExistingAssetId);

public static class ImmichUploadApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Asks which of these SHA-1 checksums the server already has (POST /assets/bulk-upload-check).</summary>
    public static async Task<List<UploadCheck>> CheckUploadsAsync(this ImmichClient client,
        IReadOnlyCollection<(string ClientId, string Sha1)> files, CancellationToken ct)
    {
        var body = new { assets = files.Select(f => new { id = f.ClientId, checksum = f.Sha1 }).ToList() };
        using var doc = await client.PostJsonAsync("assets/bulk-upload-check", body, ct).ConfigureAwait(false);
        return doc.RootElement.GetProperty("results").EnumerateArray().Select(r => new UploadCheck(
            r.GetProperty("id").GetString()!,
            r.GetProperty("action").GetString() == "accept",
            r.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null,
            r.TryGetProperty("assetId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null)).ToList();
    }

    /// <summary>
    /// Uploads a file as a new asset (POST /assets). Returns the asset id and whether the server
    /// reported it as a duplicate of an existing asset.
    /// </summary>
    /// <param name="sidecarPath">Optional .xmp sidecar sent along.</param>
    /// <param name="livePhotoVideoId">For the still of a live photo: id of its already uploaded video part.</param>
    public static async Task<(string Id, bool Duplicate)> UploadAssetAsync(this ImmichClient client, string path, string fileName,
        DateTime created, DateTime modified, bool isFavorite, CancellationToken ct,
        string? sidecarPath = null, string? livePhotoVideoId = null, Action<int>? onBytes = null)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var data = new StreamContent(new ProgressStream(file, onBytes), 1 << 16);
        data.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent
        {
            { data, "assetData", fileName },
            { new StringContent(created.ToUniversalTime().ToString("o")), "fileCreatedAt" },
            { new StringContent(modified.ToUniversalTime().ToString("o")), "fileModifiedAt" },
            { new StringContent(fileName), "filename" },
            { new StringContent(isFavorite ? "true" : "false"), "isFavorite" },
        };
        if (livePhotoVideoId is not null)
            form.Add(new StringContent(livePhotoVideoId), "livePhotoVideoId");
        if (sidecarPath is not null && File.Exists(sidecarPath))
            form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(sidecarPath, ct).ConfigureAwait(false)), "sidecarData", Path.GetFileName(sidecarPath));

        using var doc = await client.PostMultipartAsync("assets", form, ct).ConfigureAwait(false);
        return (doc.RootElement.GetProperty("id").GetString()!,
            doc.RootElement.TryGetProperty("status", out var st) && st.GetString() == "duplicate");
    }

    /// <summary>Read-only stream wrapper that reports how many bytes have been read (= sent).</summary>
    private sealed class ProgressStream(Stream inner, Action<int>? onBytes) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if (n > 0) onBytes?.Invoke(n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            var n = await inner.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n > 0) onBytes?.Invoke(n);
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
