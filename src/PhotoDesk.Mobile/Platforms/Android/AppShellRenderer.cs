using Android.Content.Res;
using Google.Android.Material.BottomNavigation;
using Google.Android.Material.Navigation;
using Google.Android.Material.Shape;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;
using PhotoDesk.Mobile.Pages;

namespace PhotoDesk.Mobile;

/// <summary>
/// Shell on Android, with the tab bar of Material 3: the selected tab's icon sits on a tinted "pill", every tab keeps its
/// title. (The app's Android theme is the older Material Components one, which draws no pill by itself.)
/// </summary>
public sealed class AppShellRenderer : ShellRenderer
{
    protected override IShellBottomNavViewAppearanceTracker CreateBottomNavViewAppearanceTracker(ShellItem shellItem) =>
        new TabBarLook(this, shellItem);

    private sealed class TabBarLook(IShellContext context, ShellItem item) : ShellBottomNavViewAppearanceTracker(context, item)
    {
        public override void SetAppearance(BottomNavigationView bottomView, IShellAppearanceElement appearance)
        {
            base.SetAppearance(bottomView, appearance);
            Apply(bottomView);
        }

        public override void ResetAppearance(BottomNavigationView bottomView)
        {
            base.ResetAppearance(bottomView);
            Apply(bottomView);
        }

        private static void Apply(BottomNavigationView view)
        {
            var dp = view.Resources?.DisplayMetrics?.Density ?? 1;
            view.LabelVisibilityMode = NavigationBarView.LabelVisibilityLabeled;
            view.ItemActiveIndicatorEnabled = true;
            view.ItemActiveIndicatorWidth = (int)(64 * dp);
            view.ItemActiveIndicatorHeight = (int)(32 * dp);
            view.ItemActiveIndicatorShapeAppearance = ShapeAppearanceModel.InvokeBuilder().SetAllCornerSizes(16 * dp).Build();
            view.ItemActiveIndicatorColor = ColorStateList.ValueOf(Theme.PrimaryContainer.Now.ToPlatform());
            view.ItemIconTintList = new ColorStateList(
                [[Android.Resource.Attribute.StateChecked], []],
                [Theme.OnPrimaryContainer.Now.ToPlatform().ToArgb(), Theme.TabUnselected.Now.ToPlatform().ToArgb()]);
        }
    }
}
