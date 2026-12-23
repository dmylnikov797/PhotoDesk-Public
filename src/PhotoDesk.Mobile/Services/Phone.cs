using System.Net;
using PhotoDesk.Core.Cache;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Core.Settings;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Services;

/// <summary>
/// The phone's side of PhotoDesk: settings (the session token in Android's secure storage), the connection to Immich
/// (home network first, then the internet), the offline library of the signed-in user, its sync and the picture cache.
/// The library, sync and cache are the Windows app's own code.
/// </summary>
public static class Phone
{
    private const string TokenKey = "immich-session";

    public static ConnectionManager Connection { get; } = new();
    public static MediaCache Media { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "cache"), () => Connection.Client);
    public static LibraryDb? Db { get; private set; }
    private static SyncService? _sync;
    private static readonly SemaphoreSlim SyncGate = new(1);

    static Phone() => Connection.Changed += (_, _) => RaiseStatus();

    /// <summary>A sync is running now.</summary>
    public static bool IsSyncing => SyncGate.CurrentCount == 0;

    /// <summary>Why the last sync did not go through (null: it went well, or there was none yet).</summary>
    public static string? LastSyncError { get; private set; }

    /// <summary>Raised (on the UI thread) when the connection changes or a sync starts or ends: the header's cloud follows it.</summary>
    public static event Action? StatusChanged;

    private static void RaiseStatus() => MainThread.BeginInvokeOnMainThread(() => StatusChanged?.Invoke());

    public static AppSettings Settings { get; } = new()
    {
        LocalUrl = Preferences.Get(nameof(AppSettings.LocalUrl), ""),
        ExternalUrl = Preferences.Get(nameof(AppSettings.ExternalUrl), ""),
        Email = Preferences.Get(nameof(AppSettings.Email), ""),
        LastUserId = Preferences.Get(nameof(AppSettings.LastUserId), null),
    };

    public static bool IsSignedIn => Settings.LastUserId is not null;

    /// <summary>"system", "ru" or "en" (Lang); applied at the next start.</summary>
    public const string LanguageKey = "language";

    /// <summary>
    /// The demo (debug builds, for testing and screenshots): the Windows app's made-up demo library, copied into the
    /// app's folder beforehand; no server is contacted.
    /// </summary>
    public static bool IsDemo => Preferences.Get("demo", false);

    public static bool DemoAvailable =>
        File.Exists(Path.Combine(FileSystem.AppDataDirectory, $"library-{Core.Demo.DemoMode.UserId}.db"));

    public static void StartDemo()
    {
        Preferences.Set("demo", true);
        Settings.LastUserId = Core.Demo.DemoMode.UserId;
        Preferences.Set(nameof(AppSettings.LastUserId), Settings.LastUserId);
        Db = null;
    }

    /// <summary>Raised (on the UI thread) after a sync brought changes.</summary>
    public static event Action? LibraryChanged;

    /// <summary>Raised (on the UI thread) after a change made on the phone: favorite, trash, album, date…</summary>
    public static event Action? Edited;

    /// <summary>Signs in with email and password, trying the home address first.</summary>
    /// <returns>null on success, otherwise a message for the user.</returns>
    public static async Task<string?> SignInAsync(string local, string external, string email, string password)
    {
        if (local.Length == 0 && external.Length == 0)
            return T("Укажите хотя бы один адрес сервера.");
        if (email.Length == 0 || password.Length == 0)
            return T("Укажите email и пароль.");
        if (!ImmichClient.ValidAddresses(local, external))
            return PhotoDesk.Core.Lang.Pick("Проверьте адреса серверов. Для удалённых подключений используйте HTTPS.", "Check server addresses. Use HTTPS for remote connections.");
        LoginResponseDto? login = null;
        string? error = null;
        foreach (var url in new[] { local, external }.Where(u => u.Length > 0))
        {
            try
            {
                login = await ImmichClient.LoginAsync(url, email, password, CancellationToken.None);
                break;
            }
            catch (ImmichApiException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            {
                error = T("Неверный email или пароль.");
                break;
            }
            catch (Exception ex) when (IsNetworkError(ex))
            {
                error = F("Сервер {0} не отвечает.", url);
            }
        }
        if (login is null)
            return error ?? T("Не удалось войти.");

        Settings.LocalUrl = local;
        Settings.ExternalUrl = external;
        Settings.Email = email;
        Settings.LastUserId = login.UserId;
        Preferences.Set(nameof(AppSettings.LocalUrl), local);
        Preferences.Set(nameof(AppSettings.ExternalUrl), external);
        Preferences.Set(nameof(AppSettings.Email), email);
        Preferences.Set(nameof(AppSettings.LastUserId), login.UserId);
        await SecureStorage.Default.SetAsync(TokenKey, login.AccessToken);
        return await ConnectAsync();
    }

    public static async Task SignOutAsync()
    {
        try
        {
            if (Connection.Client is { } client)
                await client.LogoutAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // Signed out locally anyway.
        }
        Connection.Disconnect();
        PhoneBackup.SetEnabled(false, false);
        SecureStorage.Default.Remove(TokenKey);
        Preferences.Remove(nameof(AppSettings.LocalUrl));
        Preferences.Remove(nameof(AppSettings.ExternalUrl));
        Preferences.Remove(nameof(AppSettings.Email));
        Settings.Email = Settings.LocalUrl = Settings.ExternalUrl = "";
        Preferences.Remove("demo");
        Preferences.Remove(nameof(AppSettings.LastUserId));
        Settings.LastUserId = null;
        Db = null;
        _sync = null;
    }

    /// <summary>Opens the user's library (works offline) and connects to the server.</summary>
    /// <returns>null when connected, otherwise why not (the offline library is still open).</returns>
    public static async Task<string?> ConnectAsync()
    {
        if (Settings.LastUserId is { } userId && Db is null)
        {
            Db = new LibraryDb(Path.Combine(FileSystem.AppDataDirectory, $"library-{userId}.db")) { UserId = userId };
            _sync = new SyncService(Db);
        }
        if (IsDemo)
            return T("Демо-режим: выдуманная библиотека, без сервера.");
        var token = await SecureStorage.Default.GetAsync(TokenKey);
        return await Connection.ConnectAsync(Settings, new ImmichCredentials(token, null));
    }

    /// <summary>Pulls the server's changes into the local library.</summary>
    public static async Task<string?> SyncAsync(IProgress<int>? progress = null)
    {
        if (Db is null || _sync is null)
            return T("Библиотека не открыта.");
        if (IsDemo)
            return null;
        if (Connection.Client is null && await ConnectAsync() is { } error)
        {
            LastSyncError = error;
            RaiseStatus();
            return error;
        }
        if (!await SyncGate.WaitAsync(0))
            return null; // already syncing
        RaiseStatus();
        try
        {
            var sync = _sync;
            var client = Connection.Client!;
            await FlushPendingAsync(client, Db);
            var result = await Task.Run(() => sync.RunAsync(client, progress, CancellationToken.None));
            if (result.Changes > 0)
                MainThread.BeginInvokeOnMainThread(() => LibraryChanged?.Invoke());
            LastSyncError = null;
        }
        catch (Exception ex) when (IsNetworkError(ex))
        {
            Connection.Disconnect();
            LastSyncError = T("Нет связи с сервером.");
        }
        catch (Exception ex)
        {
            LastSyncError = Pages.Ui.Problem(ex);
        }
        finally
        {
            SyncGate.Release();
            RaiseStatus();
        }
        return LastSyncError;
    }

    /// <summary>
    /// A change made on the phone (favorite, trash, album…). Online: server first, then the phone's copy. Offline (or the
    /// network drops): the phone's copy now, the server later — the queue is sent before the next sync. Errors the
    /// server reports are thrown to the caller.
    /// </summary>
    public static async Task ApplyAsync(LibraryOp op)
    {
        var db = Db;
        var queued = false;
        if (IsDemo)
        {
            // No server: the change stays on the phone.
        }
        else if (Connection.Client is { } client)
        {
            try
            {
                await SendAsync(client, op);
            }
            catch (Exception ex) when (IsNetworkError(ex))
            {
                Connection.Disconnect();
                queued = true;
            }
        }
        else if (db is null)
            throw new InvalidOperationException(T("Нет связи с сервером."));
        else
            queued = true;

        if (db is not null)
        {
            await Task.Run(() =>
            {
                db.ApplyLocally(op);
                if (queued)
                    db.EnqueuePending(op);
            });
        }
        if (op.Kind != LibraryOp.Rating)
            NotifyLibraryChanged();
    }

    /// <summary>The server, for changes that cannot wait in the offline queue (they need the server's answer).</summary>
    private static ImmichClient Online() =>
        IsDemo ? throw new InvalidOperationException(T("В демо-режиме это не сохраняется."))
        : Connection.Client ?? throw new InvalidOperationException(T("Это можно сделать при связи с сервером Immich."));

    /// <summary>A person's birth date (null clears it): on the server, then on the phone; the birthday screens follow.</summary>
    public static async Task SetBirthDateAsync(string personId, DateOnly? date)
    {
        await Online().SetPersonBirthDateAsync(personId, date, CancellationToken.None);
        if (Db is { } db)
            await Task.Run(() => db.SetBirthDate(personId, date));
        MainThread.BeginInvokeOnMainThread(() => LibraryChanged?.Invoke());
    }

    /// <summary>A new album with these photos (it can be empty); the library is synced so it shows up at once.</summary>
    public static async Task<AlbumDto> CreateAlbumAsync(string name, IReadOnlyCollection<string> assetIds)
    {
        var album = await Online().CreateAlbumAsync(name, assetIds);
        await SyncAsync();
        NotifyLibraryChanged();
        return album;
    }

    /// <summary>
    /// Only use a server address explicitly configured by the account owner.
    /// </summary>
    public static async Task<string> CreateShareLinkAsync(IReadOnlyCollection<string> assetIds)
    {
        var client = Online();
        var root = string.IsNullOrWhiteSpace(Settings.ExternalUrl) ? client.ApiUrl : ImmichClient.NormalizeApiUrl(Settings.ExternalUrl);
        var key = await client.CreateSharedLinkAsync(assetIds);
        return $"{root[..^4]}/share/{Uri.EscapeDataString(key)}";
    }

    /// <summary>Tells the open screens that the library on the phone changed (a date, a description…).</summary>
    public static void NotifyLibraryChanged() => MainThread.BeginInvokeOnMainThread(() => Edited?.Invoke());

    /// <summary>True when the last change could not reach the server and waits in the queue.</summary>
    public static bool IsOffline => !IsDemo && Connection.Client is null;

    private static async Task FlushPendingAsync(ImmichClient client, LibraryDb db)
    {
        foreach (var pending in await Task.Run(db.GetPending))
        {
            try
            {
                await SendAsync(client, pending.Op);
            }
            catch (ImmichApiException)
            {
                // Rejected by the server (e.g. the photo is gone); the sync that follows brings the true state.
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
        _ => Task.CompletedTask,
    };

    /// <summary>A picture (thumbnail, preview, face) as an image source, from the cache or the server.</summary>
    public static async Task<ImageSource?> ImageAsync(string id, MediaKind kind)
    {
        var bytes = await Media.GetAsync(id, kind);
        return bytes is null ? null : ImageSource.FromStream(() => new MemoryStream(bytes));
    }

    public static bool IsNetworkError(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or IOException
        || ex.InnerException is { } inner && IsNetworkError(inner);
}
