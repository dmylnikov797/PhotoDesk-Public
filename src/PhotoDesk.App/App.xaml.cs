using Microsoft.UI.Xaml;
using PhotoDesk.Core.Settings;

namespace PhotoDesk;

public partial class App : Application
{
    public App()
    {
        Core.Lang.Set(Services.AppServices.Settings.Load().Language);
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Core.Lang.Culture.Name;
        InitializeComponent();

        // Unhandled errors go to %LOCALAPPDATA%\PhotoDesk\diagnostics-v2.log, so a crash can be diagnosed afterwards.
        UnhandledException += (_, e) => LogCrash("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash("AppDomain", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash("Task", e.Exception);
            e.SetObserved();
        };
    }

    public static MainWindow? Window { get; private set; }

    public static string CrashLogPath => Path.Combine(SettingsStore.DataDir, "diagnostics-v2.log");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Programs opened from PhotoDesk (a photo viewer, the browser) inherit its current folder; outside the program
        // folder they never keep it busy when an update replaces it.
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            Environment.CurrentDirectory = SettingsStore.DataDir;
        }
        catch (Exception)
        {
        }
        InterfaceStrings.AddTo(Resources);
        Window = new MainWindow();
        Window.Activate();
    }

    /// <summary>Local diagnostic without raw messages.</summary>
    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            File.AppendAllText(CrashLogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch (Exception)
        {
        }
    }

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.DataDir);
            File.AppendAllText(CrashLogPath, $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {ex?.GetType().Name} 0x{ex?.HResult:X8}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Never throw from the crash handler.
        }
    }
}
