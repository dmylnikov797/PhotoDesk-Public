using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A photo in the "On this day" grid.</summary>
public sealed class ThumbItem(string id) : Item
{
    public string Id { get; } = id;
}

/// <summary>A year in "On this day": "5 лет назад" and its photos.</summary>
public sealed class YearGroup(string title, List<ThumbItem> photos) : List<ThumbItem>(photos)
{
    public string Title { get; } = title;
}

/// <summary>What happened on this day in past years (Immich's memories), year by year; a tap opens the photo.</summary>
public sealed class OnThisDayPage : ContentPage
{
    private readonly CollectionView _list = new()
    {
        IsGrouped = true,
        SelectionMode = SelectionMode.Single,
        ItemsLayout = new GridItemsLayout(3, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 4, VerticalItemSpacing = 4 },
    };
    private readonly Label _empty = Ui.Text("", TextSize.Small, muted: true);
    private readonly EmptyState _state = new();
    private readonly RefreshView _refresh = new();

    public OnThisDayPage()
    {
        Title = T("В этот день");
        _list.Header = new VerticalStackLayout { Padding = new Thickness(Space.L, Space.S), Children = { _empty } };
        _list.EmptyView = _state;
        _list.GroupHeaderTemplate = new DataTemplate(() =>
        {
            var label = new Label { FontSize = TextSize.Title, FontAttributes = FontAttributes.Bold, Padding = new Thickness(Space.L, Space.M, Space.L, Space.S) }
                .Paint(Label.TextColorProperty, Theme.OnSurface);
            label.SetBinding(Label.TextProperty, nameof(YearGroup.Title));
            return label;
        });
        _list.ItemTemplate = new DataTemplate(() =>
        {
            var image = new Image { Aspect = Aspect.AspectFill, HeightRequest = 120 };
            image.SetBinding(Image.SourceProperty, nameof(Item.Picture));
            return new Border { Content = image, StrokeThickness = 0, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 6 } }.Also(Ui.Placeholder);
        });
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is ThumbItem item)
            {
                _list.SelectedItem = null;
                await OpenAsync(item.Id);
            }
        };
        _refresh.Content = _list;
        _refresh.Command = new Command(async () =>
        {
            await Phone.SyncAsync();
            await LoadAsync();
            _refresh.IsRefreshing = false;
        });
        Content = _refresh;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    /// <summary>The day's photos in the viewer, all years in a row, starting from the one tapped.</summary>
    private async Task OpenAsync(string id)
    {
        if (_list.ItemsSource is not List<YearGroup> groups)
            return;
        var ids = groups.SelectMany(g => g).Select(p => p.Id).Distinct().ToList();
        await OpenAsync(Navigation, ids, id);
    }

    internal static async Task OpenAsync(INavigation navigation, IReadOnlyList<string> ids, string id)
    {
        if (Phone.Db is not { } db)
            return;
        var assets = await Task.Run(() => db.GetAssets(ids));
        var index = assets.FindIndex(a => a.Id == id);
        if (index >= 0)
            await navigation.PushAsync(new ViewerPage(assets, index, showYearMarkers: true));
    }

    private async Task LoadAsync()
    {
        if (Phone.Db is not { HasData: true } db)
        {
            _empty.IsVisible = false;
            _state.Busy(T("Библиотека загружается"), T("Воспоминания появятся, как только библиотека придёт с сервера."));
            return;
        }
        var memories = await Task.Run(() => db.GetOnThisDay(DateTime.UtcNow));
        var thisYear = DateTime.Now.Year;
        var groups = memories
            .Where(m => m.Assets.Count > 0)
            .Select(m => (Years: thisYear - (m.Data?.Year ?? thisYear), m))
            .OrderBy(x => x.Years)
            .Select(x => new YearGroup(x.Years > 0 ? F("{0} назад · {1}", Ru.Years(x.Years), x.m.Data?.Year) : T("Этот год"),
                x.m.Assets.Select(a => new ThumbItem(a.Id)).ToList()))
            .ToList();
        if (groups.Count == 0)
            _state.Show("history", T("Сегодня воспоминаний нет"), T("В этот день в прошлые годы снимков не было. Загляните завтра."));
        _empty.Text = F("{0} в прошлые годы", DateTime.Now.ToString(Pick("d MMMM", "MMMM d"), Core.Lang.Culture));
        _empty.IsVisible = groups.Count > 0;
        _list.ItemsSource = groups;
        foreach (var item in groups.SelectMany(g => g).Take(120))
            item.Picture = await Phone.ImageAsync(item.Id, MediaKind.Thumbnail);
    }
}
