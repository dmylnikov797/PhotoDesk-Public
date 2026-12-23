using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.OS;
using AndroidX.Core.View;
using Microsoft.Maui.Platform;
using PhotoDesk.Mobile.Pages;

namespace PhotoDesk.Mobile;

// SingleTask: a photo shared from another app opens in the PhotoDesk already running, not in a second copy of it.
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTask, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// "Поделиться → PhotoDesk": photos and videos, one or several (a mix of both arrives as */*).
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "image/*")]
[IntentFilter([Intent.ActionSend, Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "video/*")]
[IntentFilter([Intent.ActionSendMultiple], Categories = [Intent.CategoryDefault], DataMimeType = "*/*")]
public class MainActivity : MauiAppCompatActivity
{
    private static bool _black;

    protected override void AttachBaseContext(Context? newBase)
    {
        if (newBase?.Resources?.Configuration is not { } current)
        {
            base.AttachBaseContext(newBase);
            return;
        }
        using var config = new Configuration(current);
        config.SetLocale(Java.Util.Locale.ForLanguageTag(Core.Lang.Culture.Name));
        base.AttachBaseContext(newBase.CreateConfigurationContext(config));
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        PaintBars();
        ShareInbox.Take(this, Intent);
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        PaintBars();
    }

    /// <summary>
    /// The system bars in the page's colours (not the template's purple): the page colour with dark or light icons as
    /// the theme asks; black with light icons over the photo viewer.
    /// </summary>
    public static void SetBlackBars(bool black)
    {
        _black = black;
        (Platform.CurrentActivity as MainActivity)?.PaintBars();
    }

    private void PaintBars()
    {
        if (Window is not { } window || Resources?.Configuration is not { } config)
            return;
        var dark = _black || (config.UiMode & UiMode.NightMask) == UiMode.NightYes;
#pragma warning disable CA1422 // still honoured on the Android versions the app runs on without edge-to-edge
        window.SetStatusBarColor(_black ? Android.Graphics.Color.Black : (dark ? Pages.Theme.Surface.Dark : Pages.Theme.Surface.Light).ToPlatform());
        window.SetNavigationBarColor(_black ? Android.Graphics.Color.Black : (dark ? Pages.Theme.SurfaceContainer.Dark : Pages.Theme.SurfaceContainer.Light).ToPlatform());
#pragma warning restore CA1422
        var bars = WindowCompat.GetInsetsController(window, window.DecorView);
        bars.AppearanceLightStatusBars = !dark;
        bars.AppearanceLightNavigationBars = !dark;
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        ShareInbox.Take(this, intent);
    }
}
