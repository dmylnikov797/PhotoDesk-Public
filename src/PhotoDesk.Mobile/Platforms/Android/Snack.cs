using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Snackbar;
using Microsoft.Maui.Platform;
using PhotoDesk.Mobile.Pages;
using AView = Android.Views.View;
using AViewGroup = Android.Views.ViewGroup;

namespace PhotoDesk.Mobile;

/// <summary>
/// A short message at the bottom of the screen (Material's snackbar): "Добавлено в избранное", "Фото в корзине · Отменить".
/// It goes by itself and does not stop the user — the way to tell that something worked or did not, instead of a
/// dialog that has to be closed. It rises above the tab bar, or above <c>above</c> when a screen has its own bottom bar.
/// </summary>
public static class Snack
{
    /// <summary>How long a message with a button stays: long enough to read it and reach the button.</summary>
    private const int ActionDuration = 6000;

    public static void Show(string text, string? action = null, Func<Task>? onAction = null, View? above = null)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (Platform.CurrentActivity?.FindViewById(Android.Resource.Id.Content) is not { } root)
                return;
            var bar = Snackbar.Make(root, text, action is null ? Snackbar.LengthLong : ActionDuration);
            bar.SetBackgroundTint(Theme.InverseSurface.Now.ToPlatform());
            bar.SetTextColor(Theme.InverseOnSurface.Now.ToPlatform());
            if (bar.View.FindViewById<Android.Widget.TextView>(Resource.Id.snackbar_text) is { } label)
                label.SetMaxLines(4);
            if (action is not null)
            {
                bar.SetAction(action, button =>
                {
                    if (onAction is not null)
                        _ = onAction();
                });
                bar.SetActionTextColor(Theme.InversePrimary.Now.ToPlatform());
            }
            if ((above?.Handler?.PlatformView as AView ?? ShownTabBar(root)) is { IsShown: true } anchor)
                bar.SetAnchorView(anchor);
            bar.Show();
        });
    }

    /// <summary>A message about a failure: what went wrong in plain words, and "Повторить" when it can be tried again.</summary>
    public static void Problem(Exception ex, Func<Task>? retry = null, View? above = null) =>
        Show(Ui.Problem(ex), retry is null ? null : Core.Lang.T("Повторить"), retry, above);

    private static AView? ShownTabBar(AView view)
    {
        if (view is BottomNavigationView { IsShown: true } tabs)
            return tabs;
        if (view is AViewGroup group)
            for (var i = 0; i < group.ChildCount; i++)
                if (group.GetChildAt(i) is { } child && ShownTabBar(child) is { } found)
                    return found;
        return null;
    }
}
