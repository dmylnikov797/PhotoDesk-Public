using Android.App;
using Android.Content;
using PhotoDesk.Core;
using PhotoDesk.Core.Library;
using Application = Android.App.Application;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile;

/// <summary>
/// The morning reminder: once a day (about 9:00, Android may shift it a little to save battery) PhotoDesk looks into
/// the library saved on the phone and, if there are photos from this day in past years, shows a notification;
/// a tap opens the app. Re-armed after the phone restarts.
/// </summary>
public static class MemoriesNotifier
{
    public const string EnabledKey = "memories-notification";
    private const string Channel = "memories";
    private const int NotificationId = 9001;

    public static bool IsEnabled => Microsoft.Maui.Storage.Preferences.Get(EnabledKey, false);

    /// <summary>Arms (or disarms) the daily check.</summary>
    public static void Schedule()
    {
        var context = Application.Context;
        var alarms = (AlarmManager)context.GetSystemService(Context.AlarmService)!;
        var pending = PendingIntent.GetBroadcast(context, 0, new Intent(context, typeof(MemoriesReceiver)),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable)!;
        alarms.Cancel(pending);
        if (!IsEnabled)
            return;
        var next = DateTime.Today.AddHours(9);
        if (next <= DateTime.Now)
            next = next.AddDays(1);
        var millis = new DateTimeOffset(next).ToUnixTimeMilliseconds();
        alarms.SetInexactRepeating(AlarmType.Rtc, millis, AlarmManager.IntervalDay, pending);
    }

    /// <summary>Counts today's memories in the phone's library and notifies when there are any.</summary>
    public static void Check(Context context)
    {
        var userId = Microsoft.Maui.Storage.Preferences.Get("LastUserId", null);
        if (userId is null || !IsEnabled)
            return;
        var path = Path.Combine(Microsoft.Maui.Storage.FileSystem.AppDataDirectory, $"library-{userId}.db");
        if (!File.Exists(path))
            return;
        var memories = new LibraryDb(path).GetOnThisDay(DateTime.UtcNow).Where(m => m.Assets.Count > 0).ToList();
        if (memories.Count == 0)
            return;
        var photos = memories.Sum(m => m.Assets.Count);
        var years = memories.Select(m => DateTime.Now.Year - (m.Data?.Year ?? DateTime.Now.Year)).Where(y => y > 0).OrderBy(y => y).ToList();
        var text = years.Count == 0 ? Ru.Photos(photos)
            : F("{0} · {1} назад", Ru.Photos(photos), string.Join(", ", years.Take(4).Select(Ru.Years)));

        var manager = (NotificationManager)context.GetSystemService(Context.NotificationService)!;
        manager.CreateNotificationChannel(new NotificationChannel(Channel, T("В этот день"), NotificationImportance.Default)
        {
            Description = T("Утреннее напоминание о фото этого дня из прошлых лет"),
        });
        var open = context.PackageManager!.GetLaunchIntentForPackage(context.PackageName!)!;
        var tap = PendingIntent.GetActivity(context, 0, open, PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(context, Channel)
            .SetSmallIcon(Resource.Mipmap.appicon)!
            .SetContentTitle(T("В этот день"))!
            .SetContentText(text)!
            .SetContentIntent(tap)!
            .SetAutoCancel(true)!
            .Build()!;
        manager.Notify(NotificationId, notification);
    }
}

/// <summary>Fires every morning (see <see cref="MemoriesNotifier.Schedule"/>).</summary>
[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class MemoriesReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null)
            return;
        var pending = GoAsync();
        Task.Run(() =>
        {
            try
            {
                MemoriesNotifier.Check(context);
            }
            catch (Exception)
            {
                // No reminder today; the app works as usual.
            }
            finally
            {
                pending?.Finish();
            }
        });
    }
}

/// <summary>Alarms are forgotten when the phone restarts: arm the morning check again.</summary>
[BroadcastReceiver(Enabled = true, Exported = true)]
[IntentFilter([Intent.ActionBootCompleted])]
public sealed class BootReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (intent?.Action == Intent.ActionBootCompleted)
        {
            MemoriesNotifier.Schedule();
            PhoneBackup.Schedule();
        }
    }
}
