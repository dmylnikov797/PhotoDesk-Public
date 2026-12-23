using System.Collections.Concurrent;
using PhotoDesk.Core.Immich;

namespace PhotoDesk.Core.Cache;

/// <summary>
/// Disk cache for thumbnails, previews and face images. Files are keyed by asset/person id,
/// so a picture is downloaded once and then served offline.
/// </summary>
public sealed class MediaCache(string rootDir, Func<ImmichClient?> clientProvider)
{
    private readonly SemaphoreSlim _network = new(6);
    private readonly ConcurrentDictionary<string, Task<byte[]?>> _inflight = new();

    public string RootDir { get; } = rootDir;

    /// <summary>
    /// Rewrites a picture the system cannot decode (WebP on Windows without the WebP codec) into one it can;
    /// returns null when the picture is fine as it is. Applied to downloads and to files cached before.
    /// </summary>
    public Func<byte[], byte[]?>? Convert { get; set; }

    /// <summary>Receives download errors (the first few of a session), so a problem report shows why pictures are missing.</summary>
    public Action<string>? Log { get; set; }

    private int _logged;

    private byte[] Converted(byte[] bytes)
    {
        try
        {
            return Convert?.Invoke(bytes) ?? bytes;
        }
        catch (Exception ex)
        {
            Report($"Media: 0x{ex.HResult:X8}");
            return bytes;
        }
    }

    private void Report(string message)
    {
        if (Log is { } log && Interlocked.Increment(ref _logged) <= 20)
            log(message);
    }

    public bool Contains(string id, MediaKind kind) => File.Exists(PathFor(id, kind));

    /// <summary>The cached file of the picture, or null when it has not been downloaded yet (no waiting, no network).</summary>
    public string? CachedPath(string id, MediaKind kind)
    {
        var path = PathFor(id, kind);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// The picture as a file (downloaded first when needed), or null when unavailable — for viewers that load files
    /// themselves and keep their own memory cache (the phone's photo grid).
    /// </summary>
    public async Task<string?> GetFileAsync(string id, MediaKind kind)
    {
        var path = PathFor(id, kind);
        if (File.Exists(path) && Convert is null)
            return path;
        return await GetAsync(id, kind).ConfigureAwait(false) is null || !File.Exists(path) ? null : path;
    }

    public async Task<byte[]?> GetAsync(string id, MediaKind kind)
    {
        if (kind == MediaKind.PreviewUnedited)
        {
            // Only needed while cropping: fetched fresh, never cached.
            try
            {
                if (clientProvider() is { } c)
                    return Converted(await c.GetMediaAsync(id, kind, CancellationToken.None).ConfigureAwait(false));
                // Demo mode has no server: its previews are the originals.
                var preview = PathFor(id, MediaKind.Preview);
                return Demo.DemoMode.IsOn && File.Exists(preview) ? await File.ReadAllBytesAsync(preview).ConfigureAwait(false) : null;
            }
            catch (Exception ex) when (ex is HttpRequestException or ImmichApiException or TaskCanceledException)
            {
                return null;
            }
        }

        var path = PathFor(id, kind);
        if (File.Exists(path))
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
                if (Convert is not null)
                {
                    var converted = Converted(bytes);
                    if (!ReferenceEquals(converted, bytes))
                    {
                        // Cached before the conversion was needed: rewritten once.
                        await WriteAsync(path, converted).ConfigureAwait(false);
                        return converted;
                    }
                }
                // Previews are evicted least-recently-used first; the write time marks "last used".
                if (kind == MediaKind.Preview)
                    TryTouch(path);
                return bytes;
            }
            catch (IOException)
            {
                // Being written by a concurrent download; fall through and join it.
            }
        }

        var key = kind + "/" + id;
        return await _inflight.GetOrAdd(key, _ => Task.Run(() => DownloadAsync(key, id, kind, path))).ConfigureAwait(false);
    }

    /// <summary>Warms the cache without waiting for the result.</summary>
    public void Prefetch(string id, MediaKind kind)
    {
        if (!File.Exists(PathFor(id, kind)))
            _ = GetAsync(id, kind);
    }

    /// <summary>Forgets the cached thumbnail and preview of an asset (e.g. after it was rotated or cropped).</summary>
    public void Invalidate(string id)
    {
        foreach (var kind in new[] { MediaKind.Thumbnail, MediaKind.Preview })
        {
            try { File.Delete(PathFor(id, kind)); }
            catch (IOException) { }
        }
    }

    /// <summary>Downloads a fresh copy, replacing the cached one. Returns null if the server is unreachable.</summary>
    public async Task<byte[]?> RefreshAsync(string id, MediaKind kind)
    {
        if (clientProvider() is not { } client)
            return null;
        try
        {
            var bytes = Converted(await client.GetMediaAsync(id, kind, CancellationToken.None).ConfigureAwait(false));
            await WriteAsync(PathFor(id, kind), bytes).ConfigureAwait(false);
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or ImmichApiException or TaskCanceledException or IOException)
        {
            Report($"Media: 0x{ex.HResult:X8}");
            return null;
        }
    }

    /// <summary>Total size of cached files of one kind, in bytes.</summary>
    public long GetSize(MediaKind kind)
    {
        var dir = Path.Combine(RootDir, FolderFor(kind));
        return Directory.Exists(dir)
            ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
            : 0;
    }

    /// <summary>Deletes the least recently used files of a kind until it fits in <paramref name="maxBytes"/>.</summary>
    public void EnforceLimit(MediaKind kind, long maxBytes)
    {
        var dir = Path.Combine(RootDir, FolderFor(kind));
        if (!Directory.Exists(dir))
            return;

        var files = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
        var total = files.Sum(f => f.Length);
        foreach (var file in files.OrderBy(f => f.LastWriteTimeUtc))
        {
            if (total <= maxBytes)
                break;
            try
            {
                total -= file.Length;
                file.Delete();
            }
            catch (IOException)
            {
                // In use right now; it will be considered next time.
            }
        }
    }

    /// <summary>Removes all cached pictures (they will be downloaded again when needed).</summary>
    public void Clear()
    {
        foreach (var kind in new[] { MediaKind.Thumbnail, MediaKind.Preview, MediaKind.PersonFace })
        {
            var dir = Path.Combine(RootDir, FolderFor(kind));
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private async Task<byte[]?> DownloadAsync(string key, string id, MediaKind kind, string path)
    {
        try
        {
            var client = clientProvider();
            if (client is null)
            {
                Report("Media unavailable offline");
                return null;
            }

            await _network.WaitAsync().ConfigureAwait(false);
            byte[] bytes;
            try
            {
                bytes = await client.GetMediaAsync(id, kind, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _network.Release();
            }

            bytes = Converted(bytes);
            await WriteAsync(path, bytes).ConfigureAwait(false);
            return bytes;
        }
        catch (Exception ex) when (ex is HttpRequestException or ImmichApiException or TaskCanceledException or IOException)
        {
            Report($"Media: 0x{ex.HResult:X8}");
            return null;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private static async Task WriteAsync(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(tmp, bytes).ConfigureAwait(false);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryTouch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string FolderFor(MediaKind kind) => kind switch
    {
        MediaKind.Thumbnail => "thumbs",
        MediaKind.Preview => "previews",
        _ => "faces",
    };

    // Two-level fan-out keeps directories small with tens of thousands of files.
    private string PathFor(string id, MediaKind kind) => Path.Combine(RootDir, FolderFor(kind), id[..2], id);
}
