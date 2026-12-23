using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>An album in the list: cover, name, "41 фото · мой".</summary>
public sealed class AlbumItem(AlbumDto album) : Item
{
    public AlbumDto Album { get; } = album;
    public string Name => Album.AlbumName;
    public string Details => Core.Ru.Photos(Album.AssetCount) + " · " + (Album.Shared ? T("доступен мне") : T("мой"));
}

/// <summary>
/// The "Альбомы" tab: the user's albums and the ones shared with them, most recently filled first. A search by name and
/// chips "Все · Мои · Доступные мне" narrow the list; a tap opens the album.
/// </summary>
public sealed class AlbumsPage : ContentPage
{
    private enum Filter { All, Mine, Shared }

    private readonly CollectionView _list = new() { SelectionMode = SelectionMode.Single };
    private readonly SearchBar _search = new() { Placeholder = T("Поиск альбомов") };
    private readonly EmptyState _state = new();
    private readonly RefreshView _refresh = new();
    private readonly ChipBar _chips = new(T("Все"), T("Мои"), T("Доступные мне"));
    private List<AlbumItem> _all = [];
    private Filter _filter = Filter.All;
    private bool _stale = true;

    public AlbumsPage()
    {
        AppHeader.Attach(this, T("Альбомы"));
        _chips.Selected += index =>
        {
            _filter = (Filter)index;
            Show();
        };
        _list.Header = new VerticalStackLayout
        {
            Padding = new Thickness(Space.S, 0, Space.S, Space.S),
            Spacing = Space.S,
            Children = { _search, ChipsRow() },
        };
        _list.EmptyView = _state;
        _list.ItemTemplate = new DataTemplate(() =>
        {
            var cover = new Image { Aspect = Aspect.AspectFill, WidthRequest = 64, HeightRequest = 64 };
            cover.SetBinding(Image.SourceProperty, nameof(Item.Picture));
            var frame = new Border
            {
                Content = cover, WidthRequest = 64, HeightRequest = 64, StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
            }.Also(Ui.Placeholder);
            var name = new Label { FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation }
                .Paint(Label.TextColorProperty, Theme.OnSurface);
            name.SetBinding(Label.TextProperty, nameof(AlbumItem.Name));
            var details = new Label { FontSize = TextSize.Small }.Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
            details.SetBinding(Label.TextProperty, nameof(AlbumItem.Details));
            var row = new Grid
            {
                Padding = new Thickness(Space.L, Space.S),
                ColumnSpacing = Space.L,
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
            };
            row.Add(frame);
            row.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { name, details } }, 1);
            return row;
        });
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is AlbumItem item)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForAlbum(item.Album));
            }
        };
        _search.TextChanged += (_, _) => Show();
        _refresh.Content = _list;
        _refresh.Command = new Command(async () =>
        {
            if (await Phone.SyncAsync() is { } error)
                Snack.Show(error);
            await LoadAsync();
            _refresh.IsRefreshing = false;
        });
        Content = _refresh;
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, () => _stale = true);
        this.WhileLoaded(h => Phone.Edited += h, h => Phone.Edited -= h, () => _stale = true);
    }

    /// <summary>The filter chips, and "+ Новый" on the right: a new, empty album, opened at once.</summary>
    private Grid ChipsRow()
    {
        var create = Ui.TextButton(T("+ Новый"));
        create.Clicked += async (_, _) =>
        {
            if (await AlbumPicker.CreateAsync(this) is not { } album)
                return;
            _stale = true;
            Snack.Show(F("Создан альбом «{0}»", album.AlbumName));
            await Navigation.PushAsync(AssetsPage.ForAlbum(album));
        };
        var row = new Grid
        {
            Padding = new Thickness(Space.S, 0, 0, 0),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
        };
        row.Add(_chips);
        row.Add(create, 1);
        return row;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_stale)
            await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Phone.Db is not { HasData: true } db)
        {
            _state.Busy(T("Библиотека загружается"), T("Альбомы появятся, как только библиотека придёт с сервера."));
            return;
        }
        _stale = false;
        var albums = await Task.Run(db.GetAlbums);
        _all = albums
            .OrderByDescending(a => a.LastModifiedAssetTimestamp ?? a.UpdatedAt ?? DateTime.MinValue)
            .Select(a => new AlbumItem(a)).ToList();
        Show();
        foreach (var item in _all.Take(60))
            if (item.Album.AlbumThumbnailAssetId is { } cover)
                item.Picture = await Phone.ImageAsync(cover, MediaKind.Thumbnail);
    }

    private void Show()
    {
        var text = _search.Text?.Trim() ?? "";
        var shown = _all.Where(a => _filter switch
            {
                Filter.Mine => !a.Album.Shared,
                Filter.Shared => a.Album.Shared,
                _ => true,
            })
            .Where(a => text.Length == 0 || a.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        if (_all.Count == 0)
            _state.Show("album", T("Альбомов пока нет"), T("Создайте альбом в Immich или в PhotoDesk на компьютере — он появится здесь."));
        else if (shown.Count == 0)
            _state.Show(null, T("Ничего не нашлось"), text.Length > 0 ? T("Проверьте написание или поищите по части названия.") : T("В этой группе альбомов нет."));
        _list.ItemsSource = shown;
    }
}
