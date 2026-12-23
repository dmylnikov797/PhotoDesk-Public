using PhotoDesk.Mobile.Pages;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile;

/// <summary>
/// The tabs: photos, search, albums, the library (people, places, memories, birthdays, favorites, archive, trash,
/// the scanner). The settings open from the account badge in each tab's header.
/// </summary>
public sealed class AppShell : Shell
{
    public AppShell()
    {
        FlyoutBehavior = FlyoutBehavior.Disabled;
        // The tab icons are plain outlines; the tab bar paints them: accent when selected, grey otherwise.
        this.Paint(TabBarForegroundColorProperty, Theme.Primary)
            .Paint(TabBarTitleColorProperty, Theme.Primary)
            .Paint(TabBarUnselectedColorProperty, Theme.TabUnselected)
            .Paint(TabBarBackgroundColorProperty, Theme.SurfaceContainer)
            .Paint(BackgroundColorProperty, Theme.Surface)
            .Paint(ForegroundColorProperty, Theme.OnSurface)
            .Paint(TitleColorProperty, Theme.OnSurface);
        Items.Add(new TabBar
        {
            Items =
            {
                Tab(T("Фото"), "ic_photos.png", () => new PhotosPage()),
                Tab(T("Поиск"), "ic_search.png", () => new SearchPage()),
                Tab(T("Альбомы"), "ic_album.png", () => new AlbumsPage()),
                Tab(T("Библиотека"), "ic_library.png", () => new LibraryPage()),
            },
        });
        // Photos shared from another app: the upload screen over the tabs (also for ones shared before signing in).
        Loaded += (_, _) => ShowShared();
        this.WhileLoaded(h => ShareInbox.Arrived += h, h => ShareInbox.Arrived -= h, ShowShared);
    }

    private async void ShowShared()
    {
        if (!IsLoaded || !ShareInbox.HasNews)
            return;
        var (files, skipped, unreadable) = ShareInbox.TakeAll();
        var page = new NavigationPage(new SharePage(files, skipped, unreadable));
        page.Paint(NavigationPage.BarTextColorProperty, Theme.OnSurface).Paint(NavigationPage.BarBackgroundColorProperty, Theme.Surface);
        await Navigation.PushModalAsync(page);
    }

    private static ShellContent Tab(string title, string icon, Func<Page> page) => new()
    {
        Title = title,
        Icon = icon,
        ContentTemplate = new DataTemplate(page),
    };
}
