using Microsoft.UI.Xaml;
using PhotoDesk.Core.Immich;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Input;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

public sealed partial class AlbumsPage : Page
{
    public AlbumsPage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        if (AppServices.Connection.Client is null && !AppServices.Library.HasData)
        {
            Busy.IsActive = false;
            ShowError(T("Нет подключения к серверу. Проверьте настройки."));
            return;
        }

        Busy.IsActive = true;
        try
        {
            var albums = (await AppServices.Library.GetAlbumsAsync())
                .OrderByDescending(a => a.LastModifiedAssetTimestamp ?? a.UpdatedAt ?? DateTime.MinValue)
                .Select(a => new AlbumItem(a))
                .ToList();

            if (e.Parameter is AlbumDto created && albums.All(item => item.Album.Id != created.Id))
                albums.Insert(0, new AlbumItem(created));
            AlbumGrid.ItemsSource = albums;
            CountText.Text = albums.Count.ToString();
            CountPill.Visibility = Visibility.Visible;
            foreach (var album in albums)
                album.Load();
        }
        catch (Exception ex)
        {
            ShowError(T("Не удалось загрузить альбомы: ") + ex.Message);
        }
        finally
        {
            Busy.IsActive = false;
        }
    }

    private void AlbumGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is AlbumItem item)
            Frame.Navigate(typeof(TimelinePage), TimelineArgs.ForAlbum(item.Album));
    }

    private async void NewAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (App.Window is { } window)
            await window.CreateEmptyAlbumAsync();
    }

    private void Albums_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement target)
            ShowAlbumMenu(target, e, null);
    }

    private void Album_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AlbumItem album } target)
            ShowAlbumMenu(target, e, album);
    }

    private void ShowAlbumMenu(FrameworkElement target, RightTappedRoutedEventArgs e, AlbumItem? album)
    {
        e.Handled = true;
        var menu = new MenuFlyout();
        if (album is not null)
        {
            var open = new MenuFlyoutItem { Text = T("Открыть") };
            open.Click += (_, _) => Frame.Navigate(typeof(TimelinePage), TimelineArgs.ForAlbum(album.Album));
            menu.Items.Add(open);
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var create = new MenuFlyoutItem { Text = T("Новый альбом…") };
        create.Click += (_, _) => App.Window?.CreateAlbumFromMenu();
        menu.Items.Add(create);
        menu.ShowAt(target, e.GetPosition(target));
    }

    private void ShowError(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }
}
