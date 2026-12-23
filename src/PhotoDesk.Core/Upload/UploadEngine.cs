using System.Collections.Concurrent;
using System.Security.Cryptography;
using PhotoDesk.Core.Immich;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Core.Upload;

public enum UploadPhase
{
    Idle,
    Preparing,
    WaitingForConfirmation,
    Uploading,
    Done,
    Stopped,
    Failed,
}

/// <summary>Live counters of the upload queue; read a consistent copy with <see cref="Snapshot"/>.</summary>
public sealed class UploadProgress
{
    private long _bytesSent;
    private int _hashed, _uploaded, _duplicates, _unsupported, _failed;

    public UploadPhase Phase { get; set; }
    public string Message { get; set; } = "";
    public int ToPrepare { get; set; }
    public int ToUpload { get; set; }
    public long BytesToSend { get; set; }
    public int AwaitingConfirmation { get; set; }
    public long AwaitingBytes { get; set; }
    public string? CurrentFile { get; set; }
    public ConcurrentQueue<string> RecentErrors { get; } = new();

    public long BytesSent => Interlocked.Read(ref _bytesSent);

    internal void AddBytes(long n) => Interlocked.Add(ref _bytesSent, n);
    internal void Hashed() => Interlocked.Increment(ref _hashed);
    internal void Uploaded() => Interlocked.Increment(ref _uploaded);
    internal void Duplicate() => Interlocked.Increment(ref _duplicates);
    internal void Unsupported() => Interlocked.Increment(ref _unsupported);
    internal void Failed(string message)
    {
        Interlocked.Increment(ref _failed);
        RecentErrors.Enqueue(message);
        while (RecentErrors.Count > 30) RecentErrors.TryDequeue(out _);
    }

    public UploadSnapshot Snapshot() => new(Phase, Message, ToPrepare, _hashed, ToUpload, _uploaded, _duplicates, _unsupported, _failed,
        BytesToSend, BytesSent, AwaitingConfirmation, AwaitingBytes, CurrentFile, RecentErrors.ToArray());
}

public sealed record UploadSnapshot(
    UploadPhase Phase, string Message, int ToPrepare, int Hashed, int ToUpload, int Uploaded, int Duplicates, int Unsupported,
    int Failed, long BytesToSend, long BytesSent, int AwaitingConfirmation, long AwaitingBytes, string? CurrentFile, string[] RecentErrors);

/// <summary>
/// Works through the upload queue: SHA-1 of each file → the server's duplicate check → upload of what is new.
/// Manual uploads wait for confirmation after the check (so the user sees what is new first);
/// Live photos (photo + video with the same name)
/// are linked, .xmp sidecars are sent along, files can go into an album.
/// </summary>
public sealed class UploadEngine(ImmichClient client, UploadStore store, int parallelism = 2)
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".tif", ".tiff", ".bmp", ".avif", ".jxl",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".srw", ".pef", ".raw",
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".3gp", ".mts", ".m2ts", ".webm", ".wmv", ".mpg", ".mpeg",
    };

    private static readonly HashSet<string> LiveStillExtensions = new(StringComparer.OrdinalIgnoreCase) { ".heic", ".heif", ".jpg", ".jpeg" };
    private static readonly HashSet<string> LiveVideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mov", ".mp4" };

    /// <summary>Files and folders (recursively) → supported media files, skipping hidden/system entries.</summary>
    public static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                if (Extensions.Contains(Path.GetExtension(path)))
                    yield return path;
                continue;
            }
            if (!Directory.Exists(path))
                continue;
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                if (Extensions.Contains(Path.GetExtension(file)))
                    yield return file;
            }
        }
    }

    public async Task RunAsync(UploadProgress p, PauseGate pause, CancellationToken ct)
    {
        try
        {
            store.ResetInterrupted();
            await PrepareAsync(p, pause, ct);
            await UploadAsync(p, pause, ct);

            var waiting = store.Get(UploadState.Ready).Where(i => !i.Confirmed && i.Source == UploadStore.SourceManual).ToList();
            p.AwaitingConfirmation = waiting.Count;
            p.AwaitingBytes = waiting.Sum(i => i.Size);
            p.Phase = waiting.Count > 0 ? UploadPhase.WaitingForConfirmation : UploadPhase.Done;
            p.Message = waiting.Count > 0 ? T("Проверка готова — подтвердите загрузку.") : T("Загрузка завершена.");
        }
        catch (OperationCanceledException)
        {
            p.Phase = UploadPhase.Stopped;
            p.Message = T("Остановлено. Очередь сохранена и продолжится при следующем запуске.");
        }
        catch (Exception ex)
        {
            p.Phase = UploadPhase.Failed;
            p.Message = T("Ошибка: ") + ex.Message;
        }
        finally
        {
            p.CurrentFile = null;
        }
    }

    /// <summary>Hash new files and ask the server which ones it already has.</summary>
    private async Task PrepareAsync(UploadProgress p, PauseGate pause, CancellationToken ct)
    {
        var pending = store.Get(UploadState.Pending);
        if (pending.Count == 0)
            return;
        p.Phase = UploadPhase.Preparing;
        p.ToPrepare = pending.Count;

        foreach (var batch in pending.Chunk(500))
        {
            p.Message = T("Считаем контрольные суммы и проверяем дубли…");
            var hashes = new ConcurrentDictionary<long, string>();
            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (item, token) =>
            {
                await pause.WaitAsync(token);
                p.CurrentFile = Path.GetFileName(item.Path);
                try
                {
                    var sha = item.Sha1 ?? await Sha1Async(item.Path, token);
                    store.SetHash(item.Id, sha);
                    hashes[item.Id] = sha;
                }
                catch (IOException ex)
                {
                    store.SetState(item.Id, UploadState.Failed, error: ex.Message);
                    p.Failed($"{Path.GetFileName(item.Path)}: {ex.Message}");
                }
                p.Hashed();
            });

            var checks = await client.CheckUploadsAsync(hashes.Select(h => (h.Key.ToString(), h.Value)).ToList(), ct);
            var byId = batch.ToDictionary(i => i.Id);
            var albumAdds = new Dictionary<string, List<string>>();
            foreach (var check in checks)
            {
                var item = byId[long.Parse(check.ClientId)];
                if (check.Accept)
                {
                    store.SetState(item.Id, UploadState.Ready);
                }
                else if (check.Reason == "duplicate")
                {
                    store.SetState(item.Id, UploadState.Duplicate, check.ExistingAssetId);
                    p.Duplicate();
                    // An already uploaded file still goes into the chosen album.
                    if (item.Confirmed && item.AlbumId is { } album && check.ExistingAssetId is { } existing)
                        Add(albumAdds, album, existing);
                }
                else
                {
                    store.SetState(item.Id, UploadState.Unsupported, error: T("формат не поддерживается сервером"));
                    p.Unsupported();
                }
            }
            await AddToAlbumsAsync(albumAdds, ct);
        }
    }

    /// <summary>Upload confirmed files.</summary>
    private async Task UploadAsync(UploadProgress p, PauseGate pause, CancellationToken ct)
    {
        var ready = store.Get(UploadState.Ready).Where(i => i.Confirmed && i.Source == UploadStore.SourceManual).ToList();
        if (ready.Count == 0)
            return;
        p.Phase = UploadPhase.Uploading;
        p.ToUpload = ready.Count;
        p.BytesToSend = ready.Sum(i => i.Size);
        p.Message = T("Загружаем в Immich…");

        // Live photos: the video part goes first, then the still is linked to it.
        var all = store.Get();
        var videoByBase = all.Where(i => LiveVideoExtensions.Contains(Path.GetExtension(i.Path)))
            .GroupBy(i => BaseKey(i.Path)).ToDictionary(g => g.Key, g => g.First());
        bool IsLiveVideo(UploadItem i) => LiveVideoExtensions.Contains(Path.GetExtension(i.Path))
                                          && all.Any(o => o.Id != i.Id && LiveStillExtensions.Contains(Path.GetExtension(o.Path)) && BaseKey(o.Path) == BaseKey(i.Path));
        var liveVideos = ready.Where(IsLiveVideo).ToList();
        var others = ready.Except(liveVideos).ToList();
        var uploadedIds = new ConcurrentDictionary<long, string>();

        var albumAdds = new Dictionary<string, List<string>>();
        var albumLock = new object();
        async Task UploadOne(UploadItem item, CancellationToken token)
        {
            await pause.WaitAsync(token);
            p.CurrentFile = Path.GetFileName(item.Path);
            store.SetState(item.Id, UploadState.Uploading);
            try
            {
                var info = new FileInfo(item.Path);
                var created = info.CreationTimeUtc < info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
                string? liveVideoId = null;
                if (LiveStillExtensions.Contains(info.Extension) && videoByBase.TryGetValue(BaseKey(item.Path), out var video))
                    liveVideoId = uploadedIds.GetValueOrDefault(video.Id) ?? store.Get().FirstOrDefault(x => x.Id == video.Id)?.AssetId;

                var sent = 0L;
                var (assetId, duplicate) = await client.UploadAssetAsync(item.Path, info.Name, created, info.LastWriteTimeUtc, false, token,
                    SidecarFor(item.Path), liveVideoId, n => { sent += n; p.AddBytes(n); });
                uploadedIds[item.Id] = assetId;
                store.SetState(item.Id, duplicate ? UploadState.Duplicate : UploadState.Done, assetId);
                if (duplicate) p.Duplicate(); else p.Uploaded();
                if (item.AlbumId is { } album)
                    lock (albumLock) Add(albumAdds, album, assetId);
            }
            catch (OperationCanceledException)
            {
                store.SetState(item.Id, UploadState.Ready);
                throw;
            }
            catch (Exception ex)
            {
                store.SetState(item.Id, UploadState.Failed, error: ex.Message);
                p.Failed($"{Path.GetFileName(item.Path)}: {ex.Message}");
            }
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct };
        await Parallel.ForEachAsync(liveVideos, options, (item, token) => new ValueTask(UploadOne(item, token)));
        await Parallel.ForEachAsync(others, options, (item, token) => new ValueTask(UploadOne(item, token)));
        await AddToAlbumsAsync(albumAdds, ct);
    }

    private async Task AddToAlbumsAsync(Dictionary<string, List<string>> adds, CancellationToken ct)
    {
        foreach (var (album, ids) in adds)
        {
            foreach (var chunk in ids.Chunk(500))
                await client.AddToAlbumAsync(album, chunk, ct);
        }
        adds.Clear();
    }

    private static void Add(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = [];
        list.Add(value);
    }

    private static string BaseKey(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? "", Path.GetFileNameWithoutExtension(path)).ToUpperInvariant();

    /// <summary>"IMG_1.jpg.xmp" or "IMG_1.xmp" next to the file.</summary>
    private static string? SidecarFor(string path)
    {
        foreach (var candidate in new[] { path + ".xmp", Path.ChangeExtension(path, ".xmp") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    private static async Task<string> Sha1Async(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        return Convert.ToBase64String(await SHA1.HashDataAsync(file, ct));
    }
}
