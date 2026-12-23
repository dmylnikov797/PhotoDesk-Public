using System.Globalization;
using System.Security.Cryptography;
using Android.App;
using Android.App.Job;
using Android.Content;
using Android.Provider;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile;

/// <summary>
/// Photos and videos taken with the phone's camera (the DCIM folder) go to Immich by themselves: Android runs
/// <see cref="BackupJob"/> about every 15 minutes when its conditions hold (Wi-Fi only, while charging — as chosen).
/// Each file is checked against the server by its SHA-1 first, so nothing already in Immich is sent again; what was
/// sent is remembered on the phone (id, size, date) and not even hashed again.
/// </summary>
public static class PhoneBackup
{
    public const string EnabledKey = "backup-enabled";
    public const string WifiOnlyKey = "backup-wifi-only";
    public const string ChargingOnlyKey = "backup-charging-only";
    private const string SinceKey = "backup-since";
    private const string LastRunKey = "backup-last-run";
    private const string LastResultKey = "backup-last-result";
    private const int JobId = 4207;

    private static readonly SemaphoreSlim Gate = new(1);

    public static bool IsEnabled => Preferences.Get(EnabledKey, false);
    public static bool WifiOnly => Preferences.Get(WifiOnlyKey, true);
    public static bool ChargingOnly => Preferences.Get(ChargingOnlyKey, false);
    public static bool IsRunning => Gate.CurrentCount == 0;

    /// <summary>"Сегодня в 14:05: загружено 3 фото" — or why nothing was sent.</summary>
    public static string LastResult
    {
        get
        {
            var text = Preferences.Get(LastResultKey, "");
            if (text.Length == 0)
                return T("Ещё не запускалась.");
            var when = DateTime.FromBinary(Preferences.Get(LastRunKey, 0L));
            var day = when.Date == DateTime.Today ? T("Сегодня") : when.Date == DateTime.Today.AddDays(-1) ? T("Вчера") : when.ToString(Pick("d MMMM", "MMMM d"), Core.Lang.Culture);
            return F("{0} в {1:HH:mm}: {2}", day, when, text);
        }
    }

    /// <summary>The permission to read the phone's photos and videos (asked once).</summary>
    public static async Task<bool> RequestAccessAsync()
    {
        var status = await Permissions.RequestAsync<MediaRead>();
        return status == PermissionStatus.Granted;
    }

    public static bool HasAccess() =>
        OperatingSystem.IsAndroidVersionAtLeast(33)
            ? Platform.AppContext.CheckSelfPermission(Android.Manifest.Permission.ReadMediaImages) == Android.Content.PM.Permission.Granted
            : Platform.AppContext.CheckSelfPermission(Android.Manifest.Permission.ReadExternalStorage) == Android.Content.PM.Permission.Granted;

    /// <summary>Turns the backup on (with or without the photos taken before) or off.</summary>
    public static void SetEnabled(bool enabled, bool includeOlder)
    {
        Preferences.Set(EnabledKey, enabled);
        if (enabled)
            Preferences.Set(SinceKey, includeOlder ? 0L : DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Schedule();
    }

    /// <summary>Asks Android to run the backup regularly under the chosen conditions (or stops it).</summary>
    public static void Schedule()
    {
        var scheduler = (JobScheduler?)Platform.AppContext.GetSystemService(Context.JobSchedulerService);
        if (scheduler is null)
            return;
        scheduler.Cancel(JobId);
        if (!IsEnabled || Phone.IsDemo)
            return;
        var job = new JobInfo.Builder(JobId, new ComponentName(Platform.AppContext, Java.Lang.Class.FromType(typeof(BackupJob))))
            .SetRequiredNetworkType(WifiOnly ? NetworkType.Unmetered : NetworkType.Any)!
            .SetRequiresCharging(ChargingOnly)!
            .SetPeriodic(15 * 60 * 1000)!
            .SetPersisted(true)!
            .Build();
        scheduler.Schedule(job);
    }

    /// <summary>One pass: finds new camera files and uploads them. Returns a line for the user.</summary>
    public static async Task<string> RunAsync(IProgress<string>? progress, CancellationToken ct)
    {
        if (Phone.IsDemo)
            return T("В демо-режиме загрузка не работает.");
        if (!HasAccess())
            return Save(T("нет разрешения на доступ к фото."));
        if (!await Gate.WaitAsync(0, ct))
            return T("Загрузка уже идёт.");
        try
        {
            if (Phone.Connection.Client is null && await Phone.ConnectAsync() is { } error)
                return Save(T("нет связи с сервером."));
            var client = Phone.Connection.Client!;
            var done = Done.Load();
            var files = Find(Preferences.Get(SinceKey, 0L)).Where(f => !done.Contains(f.Key)).ToList();
            if (files.Count == 0)
                return Save(T("новых снимков нет."));

            int uploaded = 0, already = 0, failed = 0;
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (Phone.Connection.Client != client) break;
                var file = files[i];
                progress?.Report(F("Загружаем {0} из {1}…", i + 1, files.Count));
                try
                {
                    var path = Readable(file);
                    string sha1;
                    await using (var stream = File.OpenRead(path))
                        sha1 = Convert.ToBase64String(await SHA1.HashDataAsync(stream, ct));
                    var check = (await client.CheckUploadsAsync([(file.Key, sha1)], ct)).FirstOrDefault();
                    if (check is { Accept: false })
                        already++;
                    else
                    {
                        await client.UploadAssetAsync(path, file.Name, file.Taken, file.Modified, false, ct);
                        uploaded++;
                    }
                    if (path != file.Path)
                        File.Delete(path);
                    done.Add(file.Key);
                }
                catch (Exception ex) when (Phone.IsNetworkError(ex))
                {
                    done.Save();
                    Phone.Connection.Disconnect();
                    return Save(F("связь прервалась; загружено {0}, остальное — в следующий раз.", Core.Ru.Photos(uploaded)));
                }
                catch (Exception)
                {
                    failed++;
                }
                if (i % 10 == 9)
                    done.Save();
            }
            done.Save();
            if (uploaded > 0)
                _ = Phone.SyncAsync();
            var line = uploaded > 0 ? F("загружено {0}", Core.Ru.Photos(uploaded)) : T("новых снимков нет");
            if (already > 0)
                line += F(", уже были на сервере: {0}", already);
            if (failed > 0)
                line += F(", не получилось: {0}", failed);
            return Save(line + ".");
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Save(string result)
    {
        Preferences.Set(LastRunKey, DateTime.Now.ToBinary());
        Preferences.Set(LastResultKey, result);
        return result;
    }

    private sealed record CameraFile(string Key, string Path, string Name, Android.Net.Uri Uri, DateTime Taken, DateTime Modified);

    /// <summary>Photos and videos in DCIM (the camera's folder), oldest first, added after <paramref name="since"/>.</summary>
    private static List<CameraFile> Find(long since)
    {
        var result = new List<CameraFile>();
        var resolver = Platform.AppContext.ContentResolver!;
        foreach (var collection in new[] { MediaStore.Images.Media.ExternalContentUri!, MediaStore.Video.Media.ExternalContentUri! })
        {
            string[] columns =
            [
                IBaseColumns.Id, MediaStore.IMediaColumns.Data!, MediaStore.IMediaColumns.DisplayName!, MediaStore.IMediaColumns.Size!,
                MediaStore.IMediaColumns.DateAdded!, MediaStore.IMediaColumns.DateModified!, MediaStore.IMediaColumns.DateTaken!,
            ];
            using var cursor = resolver.Query(collection, columns,
                $"{MediaStore.IMediaColumns.Data} LIKE ? AND {MediaStore.IMediaColumns.DateAdded} >= ?",
                ["%/DCIM/%", since.ToString(CultureInfo.InvariantCulture)], $"{MediaStore.IMediaColumns.DateAdded} ASC");
            if (cursor is null)
                continue;
            while (cursor.MoveToNext())
            {
                var id = cursor.GetLong(0);
                var path = cursor.GetString(1) ?? "";
                var size = cursor.GetLong(3);
                var modified = DateTimeOffset.FromUnixTimeSeconds(cursor.GetLong(5)).UtcDateTime;
                var taken = cursor.IsNull(6) ? modified : DateTimeOffset.FromUnixTimeMilliseconds(cursor.GetLong(6)).UtcDateTime;
                if (size <= 0)
                    continue; // still being written
                result.Add(new CameraFile($"{id}:{size}:{cursor.GetLong(5)}", path, cursor.GetString(2) ?? System.IO.Path.GetFileName(path),
                    ContentUris.WithAppendedId(collection, id), taken, modified));
            }
        }
        return result.OrderBy(f => f.Taken).ToList();
    }

    /// <summary>The file itself when it can be read directly, otherwise a copy in the app's cache.</summary>
    private static string Readable(CameraFile file)
    {
        try
        {
            if (file.Path.Length > 0)
            {
                using var _ = File.OpenRead(file.Path);
                return file.Path;
            }
        }
        catch (Exception)
        {
            // Scoped storage: read through the content resolver instead.
        }
        var copy = System.IO.Path.Combine(FileSystem.CacheDirectory, "upload-" + file.Name);
        using (var input = Platform.AppContext.ContentResolver!.OpenInputStream(file.Uri)!)
        using (var output = File.Create(copy))
            input.CopyTo(output);
        return copy;
    }

    /// <summary>The files already sent (or found on the server), one key per line.</summary>
    private sealed class Done : HashSet<string>
    {
        private readonly string FilePath = System.IO.Path.Combine(FileSystem.AppDataDirectory, $"backup-{Phone.Settings.LastUserId}.txt");

        public static Done Load()
        {
            var done = new Done();
            if (File.Exists(done.FilePath))
                foreach (var line in File.ReadAllLines(done.FilePath))
                    done.Add(line);
            return done;
        }

        public void Save() => File.WriteAllLines(FilePath, this);
    }

    /// <summary>Reading photos and videos: two permissions on Android 13+, the storage one before.</summary>
    private sealed class MediaRead : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(33)
                ? [(Android.Manifest.Permission.ReadMediaImages, true), (Android.Manifest.Permission.ReadMediaVideo, true)]
                : [(Android.Manifest.Permission.ReadExternalStorage, true)];
    }
}

/// <summary>Android starts this now and then (see <see cref="PhoneBackup.Schedule"/>); it uploads the new camera files.</summary>
[Service(Name = "org.photodesk.publicclient.BackupJob", Permission = "android.permission.BIND_JOB_SERVICE", Exported = true)]
public sealed class BackupJob : JobService
{
    private CancellationTokenSource? _cts;

    public override bool OnStartJob(JobParameters? args)
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await PhoneBackup.RunAsync(null, token);
            }
            catch (Exception)
            {
                // Tried again on the next run.
            }
            JobFinished(args, false);
        });
        return true;
    }

    public override bool OnStopJob(JobParameters? args)
    {
        _cts?.Cancel();
        return true; // conditions no longer hold: run again later
    }
}
