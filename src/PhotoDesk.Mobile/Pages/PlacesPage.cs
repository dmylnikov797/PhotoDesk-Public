using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A place in the grid: a cover photo, the city and how many photos.</summary>
public sealed class PlaceItem(PlaceSummary place) : Item
{
    public PlaceSummary Place { get; } = place;
    public string City => Place.City;
    public string Details => Core.Ru.Photos(Place.PhotoCount);
}

/// <summary>
/// Where the photos were taken, two ways (chips at the top): the map — OpenStreetMap with the photos in clusters
/// (<see cref="MapView"/>); a tap on a cluster zooms in, on a photo opens it; "Показать N фото" lists what is in view —
/// and the cities, the most photographed first, with a cover each.
/// </summary>
public sealed class PlacesPage : ContentPage
{
    private readonly ChipBar _chips = new(T("Карта"), T("Города"));
    private readonly Grid _mapLayer = new();
    private readonly EmptyState _mapState = new();
    private readonly Button _show = Ui.Primary("");
    private MapView? _map;
    private readonly CollectionView _list = new()
    {
        IsVisible = false,
        SelectionMode = SelectionMode.Single,
        ItemsLayout = new GridItemsLayout(2, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = Space.M, VerticalItemSpacing = Space.M },
    };
    private readonly EmptyState _listState = new();
    private bool _listLoaded;

    public PlacesPage(bool cities = false)
    {
        Title = T("Места");

        // ---- The map ----
        _show.IsVisible = false;
        _show.HorizontalOptions = LayoutOptions.Center;
        _show.VerticalOptions = LayoutOptions.End;
        _show.Margin = new Thickness(Space.L, Space.L, Space.L, Space.XL);
        _show.Padding = new Thickness(Space.XL, 0);
        _show.Shadow = new Shadow { Opacity = 0.3f, Radius = 8, Offset = new Point(0, 2) };
        _show.Clicked += async (_, _) => await ShowAreaAsync();
        _mapState.Paint(BackgroundColorProperty, Theme.Surface);

        // ---- The cities ----
        _list.Margin = new Thickness(Space.L, Space.S);
        _list.EmptyView = _listState;
        _list.ItemTemplate = new DataTemplate(() =>
        {
            var cover = new Image { Aspect = Aspect.AspectFill, HeightRequest = 150 };
            cover.SetBinding(Image.SourceProperty, nameof(Item.Picture));
            var frame = new Border { Content = cover, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 16 } }.Also(Ui.Placeholder);
            var city = new Label { FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation }
                .Paint(Label.TextColorProperty, Theme.OnSurface);
            city.SetBinding(Label.TextProperty, nameof(PlaceItem.City));
            var details = new Label { FontSize = TextSize.Small }.Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
            details.SetBinding(Label.TextProperty, nameof(PlaceItem.Details));
            return new VerticalStackLayout { Spacing = 2, Children = { frame, city.Also(c => c.Margin = new Thickness(Space.XS, Space.S, Space.XS, 0)), details.Also(d => d.Margin = new Thickness(Space.XS, 0)) } };
        });
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is PlaceItem item)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForPlace(item.Place.Country, item.Place.City));
            }
        };

        _chips.Index = cities ? 1 : 0;
        _chips.Selected += async _ => await ShowModeAsync();
        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        layout.Add(new ContentView { Padding = new Thickness(Space.L, Space.S), Content = _chips });
        layout.Add(_mapLayer, 0, 1);
        layout.Add(_list, 0, 1);
        Content = layout;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ShowModeAsync();
    }

    private async Task ShowModeAsync()
    {
        var onMap = _chips.Index == 0;
        _mapLayer.IsVisible = onMap;
        _list.IsVisible = !onMap;
        if (onMap)
            OpenMap();
        else
            await LoadCitiesAsync();
    }

    // ---- The map ----

    /// <summary>Made the first time it is shown: the web view and its tiles are not loaded for nothing.</summary>
    private void OpenMap()
    {
        if (_map is not null)
            return;
        if (Phone.Db is not { HasData: true })
        {
            _mapLayer.Add(_mapState);
            _mapState.Busy(T("Библиотека загружается"));
            return;
        }
        _map = new MapView();
        _map.Message += OnMapMessage;
        _mapLayer.Clear();
        _mapLayer.Add(_map);
        _mapLayer.Add(_mapState);
        _mapLayer.Add(_show);
        _mapState.Busy(T("Открываем карту…"));
    }

    private async void OnMapMessage(string kind, string value)
    {
        switch (kind)
        {
            case "ready":
                if (value == "0")
                    _mapState.Show("place", T("На карте пока пусто"), T("Здесь появятся фото, у которых есть координаты: снятые телефоном с включённой геолокацией."));
                else
                    _mapState.Hide();
                break;
            case "area":
                var count = int.TryParse(value, out var n) ? n : 0;
                _show.IsVisible = count > 0;
                _show.Text = F("Показать {0}", Core.Ru.Photos(count));
                break;
            case "open":
                await OpenPhotoAsync(value);
                break;
            case "error":
                _show.IsVisible = false;
                _mapState.Show("cloud_off", T("Карта не загрузилась"), T("Для подложки карты нужен интернет. Фото по городам доступны и без него."),
                    T("Повторить"), () =>
                    {
                        _mapState.Busy(T("Открываем карту…"));
                        _map?.Reload();
                        return Task.CompletedTask;
                    });
                break;
        }
    }

    /// <summary>The photos in view, newest first.</summary>
    private async Task<List<LibraryAsset>> AreaAsync(string? mustHave = null)
    {
        if (_map is null || Phone.Db is not { } db)
            return [];
        var ids = await _map.AreaIdsAsync();
        if (mustHave is not null && !ids.Contains(mustHave))
            ids.Add(mustHave);
        return await Task.Run(() => db.GetAssets(ids).OrderByDescending(a => a.LocalDateTime, StringComparer.Ordinal).ToList());
    }

    private async Task ShowAreaAsync()
    {
        var assets = await AreaAsync();
        await Navigation.PushAsync(new AssetsPage(T("На карте"), _ => Task.FromResult(assets), "place", T("Здесь фото нет"), ""));
    }

    /// <summary>A photo tapped on the map: the viewer, with the other photos in view to swipe through.</summary>
    private async Task OpenPhotoAsync(string id)
    {
        var assets = await AreaAsync(id);
        var index = assets.FindIndex(a => a.Id == id);
        if (index >= 0)
            await Navigation.PushAsync(new ViewerPage(assets, index));
    }

    // ---- The cities ----

    private async Task LoadCitiesAsync()
    {
        if (_listLoaded)
            return;
        if (Phone.Db is not { HasData: true } db)
        {
            _listState.Busy(T("Библиотека загружается"));
            return;
        }
        _listLoaded = true;
        var places = (await Task.Run(() => db.GetPlaces(500))).Select(p => new PlaceItem(p)).ToList();
        if (places.Count == 0)
            _listState.Show("place", T("Мест пока нет"), T("Здесь появятся города, где сняты фото с координатами."));
        _list.ItemsSource = places;
        foreach (var item in places.Take(40))
            item.Picture = await Phone.ImageAsync(item.Place.CoverAssetId, MediaKind.Thumbnail);
    }
}
