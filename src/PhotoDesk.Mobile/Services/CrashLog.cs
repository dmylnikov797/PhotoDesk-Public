using static PhotoDesk.Core.Lang;
namespace PhotoDesk.Mobile.Services;

/// <summary>
/// Errors that would close the app are written to diagnostics-v2.log in the app's folder (the newest at the end, the file kept
/// small). «Ещё» shows that there are some and lets the person send the file — by email or a messenger.
/// </summary>
public static class CrashLog
{
    private const long MaxBytes = 256 * 1024;

    public static string FilePath => Path.Combine(FileSystem.AppDataDirectory, "diagnostics-v2.log");

    public static void Start()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("crash", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("task", e.Exception);
            e.SetObserved();
        };
#if ANDROID
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write("android", e.Exception);
#endif
    }

    public static int Count =>
        File.Exists(FilePath) ? File.ReadLines(FilePath).Count(l => l.StartsWith("=== ", StringComparison.Ordinal)) : 0;

    public static void Write(string kind, Exception? ex)
    {
        try
        {
            if (File.Exists(FilePath) && new FileInfo(FilePath).Length > MaxBytes)
            {
                // Keep the newer half.
                var text = File.ReadAllText(FilePath);
                File.WriteAllText(FilePath, text[(text.Length / 2)..]);
            }
            File.AppendAllText(FilePath,
                $"=== {DateTime.Now:yyyy-MM-dd HH:mm} {kind} PhotoDesk {AppInfo.Current.VersionString} {ex?.GetType().Name} 0x{ex?.HResult:X8}\n");
        }
        catch (Exception)
        {
            // Nothing more to do while the app is going down.
        }
    }

    public static Task ShareAsync() =>
        Share.Default.RequestAsync(new ShareFileRequest { Title = T("Журнал ошибок PhotoDesk"), File = new ShareFile(FilePath, "text/plain") });

    public static void Clear()
    {
        if (File.Exists(FilePath))
            File.Delete(FilePath);
    }
}
