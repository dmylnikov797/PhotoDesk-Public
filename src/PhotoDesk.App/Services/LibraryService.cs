using Microsoft.UI.Dispatching;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Core.Settings;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

public enum LibraryActivity
{
    Idle,
    Syncing,
    Prefetching,
}

/// <summary>
/// Owns the offline library: opens the per-user database, keeps it synced, reconnects when the
/// server comes back, replays changes made offline and downloads thumbnails in the background.
/// Events are raised on the UI thread.
/// </summary>
public sealed class LibraryService
{
    private static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReconnectInterval = TimeSpan.FromSeconds(30);
    private const int PrefetchParallelism = 3;

    private DispatcherQueue? _ui;
    private DispatcherQueueTimer? _timer;
    private SyncService? _sync;
    private CancellationTokenSource? _prefetchCts;
    private bool _syncing;
    private bool _syncAgain;
    private DateTime _lastSyncAttempt = DateTime.MinValue;

    public LibraryDb? Db { get; private set; }

    /// <summary>The local library is usable (a full sync has completed at least once).</summary>
    public bool HasData => Db?.HasData == true;

    public LibraryActivity Activity { get; private set; }
    public int SyncedRecords { get; private set; }
    public int PrefetchDone { get; private set; }
    public int PrefetchTotal { get; private set; }
    public string? LastError { get; private set; }

    /// <summary>Activity / progress changed.</summary>
    public event Action? StatusChanged;

    /// <summary>Library content changed (after a sync with changes or a local action).</summary>
    public event Action? LibraryChanged;

    public void Start(DispatcherQueue ui)
    {
        _ui = ui;
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(15);
        _timer.IsRepeating = true;
        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();
    }

    public void CloseUser()
    {
        CancelPrefetch();
        Db = null;
        _sync = null;
        _syncAgain = false;
        LastError = null;
    }

    /// <summary>Opens (or creates) the library database for a user.</summary>
    public void OpenForUser(string userId)
    {
        if (Db is not null && Db.UserId == userId)
            return;
        CancelPrefetch();
        Db = new LibraryDb(Path.Combine(SettingsStore.DataDir, $"library-{userId}.db")) { UserId = userId };
        _sync = new SyncService(Db);
        RaiseLibraryChanged();
    }

    /// <summary>Periodic work: reconnect when offline, sync every few minutes when online.</summary>
    private async Task TickAsync()
    {
        var connection = AppServices.Connection;
        if (Core.Demo.DemoMode.IsOn)
            return;
        if (connection.Client is null)
        {
            if (DateTime.UtcNow - _lastSyncAttempt < ReconnectInterval)
                return;
            _lastSyncAttempt = DateTime.UtcNow;
            if (await App.Window!.ConnectAsync() is null)
                await SyncNowAsync();
            return;
        }
        if (DateTime.UtcNow - _lastSyncAttempt >= SyncInterval)
            await SyncNowAsync();
    }

    /// <summary>Sends offline changes, pulls server changes, then tops up thumbnails.</summary>
    public async Task SyncNowAsync()
    {
        if (_syncing)
        {
            // Asked while a sync runs (e.g. right after an upload): run once more when it ends, or the new photo waits for the next round.
            _syncAgain = true;
            return;
        }
        if (Db is null || _sync is null || AppServices.Connection.Client is not { } client || !client.Credentials.CanSync)
            return;

        _syncing = true;
        _lastSyncAttempt = DateTime.UtcNow;
        LastError = null;
        SetActivity(LibraryActivity.Syncing, records: 0);
        var db = Db;
        var sync = _sync;
        try
        {
            await FlushPendingAsync(client, db);
            var progress = new Progress<int>(n => SetActivity(LibraryActivity.Syncing, records: n));
            var result = await Task.Run(() => sync.RunAsync(client, progress, CancellationToken.None));
            if (result.Changes > 0)
                RaiseLibraryChanged();
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            LastError = T("Нет связи с сервером");
            AppServices.Connection.Disconnect();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            _syncing = false;
            SetActivity(LibraryActivity.Idle);
        }
        if (_syncAgain)
        {
            _syncAgain = false;
            await SyncNowAsync();
            return;
        }

        StartPrefetch();
    }

    /// <summary>
    /// Applies a user action. Online: server first, then the local copy. Offline (or the network drops):
    /// local copy now, server later from the queue. Returns true if queued. Server errors are thrown.
    /// </summary>
    public async Task<bool> ApplyAsync(LibraryOp op)
    {
        var db = Db;
        var client = AppServices.Connection.Client;
        var queued = false;
        if (client is not null)
        {
            try
            {
                await SendAsync(client, op);
            }
            catch (Exception ex) when (IsNetworkError(ex))
            {
                queued = true;
            }
        }
        else
        {
            if (db is null)
                throw new InvalidOperationException(T("Нет подключения к серверу."));
            queued = true;
        }

        if (db is not null)
        {
            await Task.Run(() =>
            {
                db.ApplyLocally(op);
                if (queued)
                    db.EnqueuePending(op);
            });
        }
        if (op.Kind == LibraryOp.Favorite)
            AppServices.NotifyFavoritesChanged(op.Ids, op.Flag == true);
        // The stars on the tiles change in place, so a rating doesn't need every open timeline to reload.
        if (op.Kind == LibraryOp.Rating)
            Post(() => Ratings.Set(op.Ids, op.RatingValue));
        else
            RaiseLibraryChanged();
        return queued;
    }

    private static async Task FlushPendingAsync(ImmichClient client, LibraryDb db)
    {
        foreach (var pending in await Task.Run(db.GetPending))
        {
            try
            {
                await SendAsync(client, pending.Op);
            }
            catch (Exception ex) when (IsNetworkError(ex))
            {
                throw; // still offline: keep the rest of the queue
            }
            catch (ImmichApiException)
            {
                // Rejected by the server (e.g. the asset is gone); the following sync restores the true state.
            }
            await Task.Run(() => db.RemovePending(pending.Id));
        }
    }

    private static Task SendAsync(ImmichClient client, LibraryOp op) => op.Kind switch
    {
        LibraryOp.Favorite => client.UpdateAssetsAsync(op.Ids, isFavorite: op.Flag),
        LibraryOp.Visibility => client.UpdateAssetsAsync(op.Ids, visibility: op.Value),
        LibraryOp.Trash => client.TrashAssetsAsync(op.Ids),
        LibraryOp.Restore => client.RestoreFromTrashAsync(op.Ids),
        LibraryOp.AlbumAdd => client.AddToAlbumAsync(op.Value!, op.Ids),
        LibraryOp.AlbumRemove => client.RemoveFromAlbumAsync(op.Value!, op.Ids),
        LibraryOp.Rating => client.SetRatingAsync(op.Ids, op.RatingValue),
        LibraryOp.AlbumCover => client.SetAlbumCoverAsync(op.Value!, op.Ids[0]),
        _ => Task.CompletedTask,
    };

    public static bool IsNetworkError(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or IOException
        || ex.InnerException is { } inner && IsNetworkError(inner);

    // ---- Reads: local library when available, server otherwise ----

    public async Task<List<AlbumDto>> GetAlbumsAsync()
    {
        if (HasData)
            return await Task.Run(Db!.GetAlbums);
        return AppServices.Connection.Client is { } client ? await client.GetAlbumsAsync(CancellationToken.None) : [];
    }

    public async Task<List<PersonDto>> GetPeopleAsync()
    {
        if (HasData)
            return await Task.Run(Db!.GetPeople);
        return AppServices.Connection.Client is { } client ? await client.GetAllPeopleAsync(CancellationToken.None) : [];
    }

    public async Task<List<MemoryDto>> GetOnThisDayAsync(DateOnly today)
    {
        if (HasData)
        {
            var memories = await Task.Run(() => Db!.GetOnThisDay(DateTime.UtcNow));
            // The demo library has no nightly memories job: the photos nearest to this date in past years stand in.
            if (memories.Count == 0 && Core.Demo.DemoMode.IsOn)
                memories = DemoMemories(await QueryTimelineAsync(TimelineQuery.AllPhotos), today);
            return memories;
        }
        return AppServices.Connection.Client is { } client ? await client.GetOnThisDayAsync(today, CancellationToken.None) : [];
    }

    private static List<MemoryDto> DemoMemories(List<LibraryAsset> assets, DateOnly today) => assets
        .Where(a => !a.IsVideo)
        .Select(a => (a.Id, Date: DateTime.TryParse(a.LocalDateTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d : (DateTime?)null))
        .Where(a => a.Date is { } d && d.Year < today.Year)
        .Select(a => (a.Id, Date: a.Date!.Value, Gap: Math.Abs((a.Date!.Value.Date - new DateTime(a.Date!.Value.Year, today.Month, Math.Min(today.Day, DateTime.DaysInMonth(a.Date!.Value.Year, today.Month)))).TotalDays)))
        .Where(a => a.Gap <= 60)
        .GroupBy(a => a.Date.Year)
        .Where(g => g.Count() >= 3)
        .OrderByDescending(g => g.Key)
        .Take(4)
        .Select(g =>
        {
            var memory = new MemoryDto { Id = "demo-" + g.Key, Data = new MemoryDataDto { Year = g.Key } };
            memory.Assets.AddRange(g.OrderBy(a => a.Gap).Take(12).OrderBy(a => a.Date).Select(a => new AssetDto { Id = a.Id, Type = "IMAGE", LocalDateTime = a.Date }));
            return memory;
        })
        .ToList();

    /// <summary>Full details from the server (includes tags); the local copy when offline.</summary>
    public async Task<AssetDetailDto?> GetAssetDetailAsync(string id)
    {
        if (AppServices.Connection.Client is { } client)
        {
            try
            {
                return await client.GetAssetAsync(id, CancellationToken.None);
            }
            catch (Exception ex) when (IsNetworkError(ex) && Db is not null)
            {
            }
        }
        return Db is { } db ? await Task.Run(() => db.GetAssetDetail(id)) : null;
    }

    public async Task<List<LibraryAsset>> QueryTimelineAsync(TimelineQuery query) =>
        HasData ? await Task.Run(() => Db!.QueryTimeline(query)) : [];

    // ---- Search & explore ----

    /// <summary>
    /// Text → server "smart" search (most relevant first, needs the server).
    /// Metadata only → local library (newest first, works offline).
    /// </summary>
    public async Task<List<LibraryAsset>> SearchAsync(SearchFilter filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            if (AppServices.Connection.Client is not { } client)
                throw new InvalidOperationException(T("Поиск по описанию работает только при подключении к серверу. Фильтры по людям, датам и местам доступны и без сети."));
            var found = await client.SmartSearchAsync(filter, 250, CancellationToken.None);
            return found.Select(a => new LibraryAsset(
                a.Id,
                a.LocalDateTime?.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "",
                a.IsVideo, a.IsFavorite,
                a.Width is > 0 && a.Height is > 0 ? (double)a.Width.Value / a.Height.Value : 1.0,
                a.Thumbhash)).ToList();
        }
        if (!HasData)
            throw new InvalidOperationException(T("Фильтры станут доступны после первой синхронизации библиотеки."));
        return await Task.Run(() => Db!.Search(filter));
    }

    public Task<List<PersonSummary>> GetPeopleSummaryAsync(int limit, bool timelinePhotosOnly = false) =>
        HasData && Db is { } db ? Task.Run(() => db.GetPeopleSummary(limit, timelinePhotosOnly)) : Task.FromResult(new List<PersonSummary>());

    // ---- Descriptions and comments ----

    private static string DemoCommentsPath => Path.Combine(SettingsStore.DataDir, "demo-comments.json");

    /// <summary>Saves the photo's description on the server, then in the local library.</summary>
    public async Task SetDescriptionAsync(string assetId, string description)
    {
        if (!Core.Demo.DemoMode.IsOn)
        {
            var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
            await client.SetDescriptionAsync(assetId, description, CancellationToken.None);
        }
        if (HasData)
            await Task.Run(() => Db!.SetDescription(assetId, description));
    }

    /// <summary>Changes the date taken (local wall time) on the server, then in the local library; the timeline follows.</summary>
    public async Task SetDateTakenAsync(string assetId, DateTime local)
    {
        var taken = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        if (!Core.Demo.DemoMode.IsOn)
        {
            var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
            await client.SetDateTakenAsync(assetId, taken, CancellationToken.None);
        }
        if (HasData)
            await Task.Run(() => Db!.SetDateTaken(assetId, taken));
        RaiseLibraryChanged();
    }

    /// <summary>Albums the photo is in, and the comments on it in each of them (oldest first).</summary>
    public async Task<(List<(string Id, string Name)> Albums, List<PhotoComment> Comments)> GetCommentsAsync(string assetId)
    {
        var albums = HasData ? await Task.Run(() => Db!.GetAlbumsOfAsset(assetId)) : [];
        var comments = new List<PhotoComment>();
        if (Core.Demo.DemoMode.IsOn)
        {
            comments = ReadDemoComments().Where(c => c.AssetId == assetId).ToList();
        }
        else if (AppServices.Connection.Client is { } client)
        {
            foreach (var (id, name) in albums)
            {
                var list = await client.GetCommentsAsync(id, assetId, CancellationToken.None);
                comments.AddRange(list.Where(a => !string.IsNullOrWhiteSpace(a.Comment)).Select(a =>
                    new PhotoComment(assetId, id, name, a.User?.Name ?? "", a.Comment!, a.CreatedAt)));
            }
        }
        foreach (var c in comments.Where(c => c.AlbumName.Length == 0).ToList())
            comments[comments.IndexOf(c)] = c with { AlbumName = albums.FirstOrDefault(a => a.Id == c.AlbumId).Name ?? "" };
        return (albums, comments.OrderBy(c => c.CreatedAt).ToList());
    }

    public async Task AddCommentAsync(string albumId, string assetId, string text)
    {
        if (Core.Demo.DemoMode.IsOn)
        {
            var all = ReadDemoComments();
            all.Add(new PhotoComment(assetId, albumId, "", Core.Demo.DemoMode.User.Name, text, DateTime.Now));
            await File.WriteAllTextAsync(DemoCommentsPath, System.Text.Json.JsonSerializer.Serialize(all));
            return;
        }
        var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
        await client.AddCommentAsync(albumId, assetId, text, CancellationToken.None);
    }

    private static List<PhotoComment> ReadDemoComments()
    {
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<PhotoComment>>(File.ReadAllText(DemoCommentsPath)) ?? [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>Saves a birth date on the server, then in the local library. Needs a connection.</summary>
    public async Task SetBirthDateAsync(string personId, DateOnly? date)
    {
        var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
        await client.SetPersonBirthDateAsync(personId, date, CancellationToken.None);
        if (HasData)
            await Task.Run(() => Db!.SetBirthDate(personId, date));
        RaiseLibraryChanged();
    }

    /// <summary>Saves a person's name and birth date on the server, then in the local library. Needs a connection (not in demo).</summary>
    public async Task UpdatePersonAsync(string personId, string name, DateOnly? date)
    {
        if (!Core.Demo.DemoMode.IsOn)
        {
            var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
            await client.UpdatePersonAsync(personId, name, date, CancellationToken.None);
        }
        if (HasData)
            await Task.Run(() => Db!.UpdatePerson(personId, name, date));
        RaiseLibraryChanged();
    }

    public Task<List<PlaceSummary>> GetPlacesAsync(int limit) =>
        HasData ? Task.Run(() => Db!.GetPlaces(limit)) : Task.FromResult(new List<PlaceSummary>());

    public Task<List<string>> GetDistinctAsync(string field, string? whereField = null, string? whereValue = null) =>
        HasData ? Task.Run(() => Db!.GetDistinct(field, whereField, whereValue)) : Task.FromResult(new List<string>());

    public Task<List<Suggestion>> SuggestAsync(string text) =>
        HasData && text.Trim().Length >= 2 ? Task.Run(() => Db!.Suggest(text)) : Task.FromResult(new List<Suggestion>());

    public Task<List<MapPoint>> GetMapPointsAsync() =>
        HasData ? Task.Run(() => Db!.GetMapPoints()) : Task.FromResult(new List<MapPoint>());

    public Task<List<LibraryAsset>> GetAssetsAsync(IReadOnlyList<string> ids) =>
        HasData ? Task.Run(() => Db!.GetAssets(ids)) : Task.FromResult(new List<LibraryAsset>());

    public Task<Dictionary<string, int>> GetRatingsAsync(IReadOnlyList<string> ids) =>
        HasData ? Task.Run(() => Db!.GetRatings(ids)) : Task.FromResult(new Dictionary<string, int>());

    public Task<Dictionary<string, int>> GetAllRatingsAsync() =>
        HasData ? Task.Run(() => Db!.GetAllRatings()) : Task.FromResult(new Dictionary<string, int>());

    // ---- Thumbnail prefetch ----

    public void StartPrefetch()
    {
        if (!AppServices.Settings.Current.PrefetchThumbnails || Db is null || AppServices.Connection.Client is null || _prefetchCts is not null)
            return;

        var cts = _prefetchCts = new CancellationTokenSource();
        var db = Db;
        _ = Task.Run(async () =>
        {
            try
            {
                var ids = db.AllBrowsableAssetIds();
                var missing = ids.Where(id => !AppServices.Media.Contains(id, MediaKind.Thumbnail)).ToList();
                var total = ids.Count;
                var done = total - missing.Count;
                Post(() => SetPrefetch(done, total));

                await Parallel.ForEachAsync(missing,
                    new ParallelOptions { MaxDegreeOfParallelism = PrefetchParallelism, CancellationToken = cts.Token },
                    async (id, ct) =>
                    {
                        if (AppServices.Connection.Client is null)
                            throw new OperationCanceledException(); // went offline
                        await AppServices.Media.GetAsync(id, MediaKind.Thumbnail);
                        var n = Interlocked.Increment(ref done);
                        if (n % 50 == 0 || n == total)
                            Post(() => SetPrefetch(n, total));
                    });
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                Post(() =>
                {
                    if (_prefetchCts == cts) _prefetchCts = null;
                    if (Activity == LibraryActivity.Prefetching) SetActivity(LibraryActivity.Idle);
                });
            }
        });
    }

    public void CancelPrefetch()
    {
        _prefetchCts?.Cancel();
        _prefetchCts = null;
    }

    private void SetPrefetch(int done, int total)
    {
        PrefetchDone = done;
        PrefetchTotal = total;
        if (!_syncing)
            SetActivity(done < total ? LibraryActivity.Prefetching : LibraryActivity.Idle);
        else
            StatusChanged?.Invoke();
    }

    // ---- Preview cache limit ----

    public Task EnforcePreviewLimitAsync()
    {
        var limit = (long)AppServices.Settings.Current.PreviewCacheLimitMb * 1024 * 1024;
        return Task.Run(() => AppServices.Media.EnforceLimit(MediaKind.Preview, limit));
    }

    // ---- Helpers ----

    private void SetActivity(LibraryActivity activity, int? records = null)
    {
        Activity = activity;
        if (records is not null)
            SyncedRecords = records.Value;
        StatusChanged?.Invoke();
    }

    private void RaiseLibraryChanged() => Post(() => LibraryChanged?.Invoke());

    /// <summary>Tells open pages the library changed (after work done outside this service).</summary>
    public void NotifyChanged() => RaiseLibraryChanged();

    private void Post(Action action)
    {
        if (_ui is null || _ui.HasThreadAccess)
            action();
        else
            _ui.TryEnqueue(() => action());
    }
}

/// <summary>A comment on a photo; Immich keeps comments per album.</summary>
public sealed record PhotoComment(string AssetId, string AlbumId, string AlbumName, string Author, string Text, DateTime CreatedAt);
