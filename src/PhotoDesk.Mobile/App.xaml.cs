using PhotoDesk.Mobile.Pages;
using PhotoDesk.Mobile.Services;

namespace PhotoDesk.Mobile;

public partial class App : Application
{
    public App()
    {
        InitializeComponent();
        UserAppTheme = AppTheme.Unspecified;
    }

    /// <summary>Signed in: the tabs, with the library opened and synced in the background; otherwise the welcome screen.</summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        if (!Phone.IsSignedIn)
            return new Window(new NavigationPage(new WelcomePage()));
        _ = Task.Run(async () =>
        {
            await Phone.ConnectAsync();
            await Phone.SyncAsync();
        });
        _ = ArmRemindersAsync();
        PhoneBackup.Schedule();
        return new Window(new AppShell());
    }

    /// <summary>The morning "On this day" reminder: Android 13+ asks the person once whether notifications are allowed.</summary>
    public static async Task ArmRemindersAsync()
    {
        if (MemoriesNotifier.IsEnabled)
            await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.PostNotifications>());
        MemoriesNotifier.Schedule();
    }
}
