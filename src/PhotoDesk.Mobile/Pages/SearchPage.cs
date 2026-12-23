using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// The "Поиск" tab. Empty, it offers what to look at: the people and places of the library. While typing, it suggests
/// people, places and albums by name (works offline) and, first, "Искать «…»" — Immich's smart search by meaning
/// ("кот на диване", "море"), which needs the server.
/// </summary>
public sealed class SearchPage : ContentPage
{
    private readonly SearchBar _search = new() { Placeholder = T("Люди, места, альбомы или «кот на диване»") };
    private readonly ScrollView _explore = new();
    private readonly VerticalStackLayout _suggestions = new() { Padding = new Thickness(Space.L, Space.S, Space.L, Space.XL), Spacing = Space.L };
    private readonly ScrollView _suggestionsView = new() { IsVisible = false };
    private readonly CollectionView _people = Strip(110);
    private readonly CollectionView _places = Strip(160);
    private readonly Label _peopleTitle = SectionTitle(T("Люди"));
    private readonly Label _placesTitle = SectionTitle(T("Места"));
    private int _version;
    private bool _loaded;

    public SearchPage()
    {
        AppHeader.Attach(this, T("Поиск"));
        _search.Margin = new Thickness(Space.S, Space.XS, Space.S, 0);

        _people.ItemTemplate = new DataTemplate(() =>
        {
            var face = new Image { Aspect = Aspect.AspectFill, WidthRequest = 72, HeightRequest = 72 };
            face.SetBinding(Image.SourceProperty, nameof(PersonItem.Face));
            var round = new Border
            {
                Content = face, WidthRequest = 72, HeightRequest = 72, StrokeThickness = 0, StrokeShape = new Ellipse(),
                HorizontalOptions = LayoutOptions.Center,
            }.Also(Ui.Placeholder);
            var name = new Label
            {
                FontSize = TextSize.Caption, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1,
            }.Paint(Label.TextColorProperty, Theme.OnSurface);
            name.SetBinding(Label.TextProperty, nameof(PersonItem.Name));
            return new VerticalStackLayout { WidthRequest = 80, Spacing = Space.XS, Children = { round, name } };
        });
        _people.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is PersonItem item)
            {
                _people.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForPerson(item.Person));
            }
        };
        _places.ItemTemplate = new DataTemplate(() =>
        {
            var cover = new Image { Aspect = Aspect.AspectFill, WidthRequest = 120, HeightRequest = 120 };
            cover.SetBinding(Image.SourceProperty, nameof(Item.Picture));
            var frame = new Border { Content = cover, WidthRequest = 120, HeightRequest = 120, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 16 } }
                .Also(Ui.Placeholder);
            var city = new Label { FontSize = TextSize.Small, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 }.Paint(Label.TextColorProperty, Theme.OnSurface);
            city.SetBinding(Label.TextProperty, nameof(PlaceItem.City));
            return new VerticalStackLayout { WidthRequest = 120, Spacing = Space.XS, Children = { frame, city } };
        });
        _places.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is PlaceItem item)
            {
                _places.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForPlace(item.Place.Country, item.Place.City));
            }
        };

        var hint = Ui.Card(new VerticalStackLayout
        {
            Spacing = Space.XS,
            Children =
            {
                Ui.Text(T("Ищите словами"), TextSize.Body).Also(l => l.FontAttributes = FontAttributes.Bold),
                Ui.Text(T("«свадьба», «море», «кот на диване» — Immich найдёт по смыслу, даже без подписей."), TextSize.Small, muted: true),
            },
        });
        _explore.Content = new VerticalStackLayout
        {
            Padding = new Thickness(Space.L, Space.S, Space.L, Space.XL),
            Spacing = Space.M,
            Children = { hint, Header(_peopleTitle, () => Navigation.PushAsync(new PeoplePage())), _people, Header(_placesTitle, () => Navigation.PushAsync(new PlacesPage(cities: true))), _places },
        };
        _suggestionsView.Content = _suggestions;

        _search.TextChanged += async (_, _) => await SuggestAsync();
        _search.SearchButtonPressed += async (_, _) =>
        {
            if (_search.Text?.Trim() is { Length: > 0 } text)
                await Navigation.PushAsync(AssetsPage.ForText(text));
        };

        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        layout.Add(_search);
        layout.Add(_explore, 0, 1);
        layout.Add(_suggestionsView, 0, 1);
        Content = layout;
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, () => _loaded = false);
    }

    private static CollectionView Strip(double height) => new()
    {
        HeightRequest = height,
        SelectionMode = SelectionMode.Single,
        ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Horizontal) { ItemSpacing = Space.M },
        HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
    };

    private static Label SectionTitle(string text) =>
        new Label { Text = text, FontSize = TextSize.Title, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center }
            .Paint(Label.TextColorProperty, Theme.OnSurface);

    /// <summary>A section title with "Все" on the right.</summary>
    private static Grid Header(Label title, Func<Task> all)
    {
        var more = Ui.TextButton(T("Все"));
        more.Clicked += async (_, _) => await all();
        var grid = new Grid { Margin = new Thickness(0, Space.S, 0, 0), ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        grid.Add(title);
        grid.Add(more, 1);
        return grid;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loaded || Phone.Db is not { HasData: true } db)
            return;
        _loaded = true;
        var (people, places) = await Task.Run(() => (
            db.GetPeopleOverview().Where(p => !p.IsHidden && p.Name.Length > 0 && p.Photos > 0).OrderByDescending(p => p.Photos).Take(20).ToList(),
            db.GetPlaces(12)));
        _people.ItemsSource = people.Select(p => new PersonItem(p)).ToList();
        _peopleTitle.IsVisible = _people.IsVisible = people.Count > 0;
        var placeItems = places.Select(p => new PlaceItem(p)).ToList();
        _places.ItemsSource = placeItems;
        _placesTitle.IsVisible = _places.IsVisible = places.Count > 0;
        foreach (var item in placeItems)
            item.Picture = await Phone.ImageAsync(item.Place.CoverAssetId, MediaKind.Thumbnail);
    }

    /// <summary>Suggestions for what is typed, a moment after the last key.</summary>
    private async Task SuggestAsync()
    {
        var version = ++_version;
        var text = _search.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            _suggestionsView.IsVisible = false;
            _explore.IsVisible = true;
            return;
        }
        await Task.Delay(200);
        if (version != _version)
            return;
        var found = Phone.Db is { HasData: true } db ? await Task.Run(() => db.Suggest(text)) : [];
        if (version != _version)
            return;

        var smart = new ListRow("search", F("Искать «{0}»", text), T("по смыслу — на сервере Immich"), chevron: true)
        {
            Clicked = () => Navigation.PushAsync(AssetsPage.ForText(text)),
        };
        var rows = new List<ListRow> { smart };
        foreach (var s in found)
        {
            var (icon, open) = s.Kind switch
            {
                SuggestionKind.Person => ("people", (Func<Task>)(() => Navigation.PushAsync(AssetsPage.ForPerson(new PersonInfo(s.Id, s.Title, null, false, 0, null, null))))),
                SuggestionKind.Place => ("place", () => Navigation.PushAsync(AssetsPage.ForPlace(s.Detail, s.Title))),
                _ => ("album", () => Navigation.PushAsync(AssetsPage.ForAlbum(new AlbumDto { Id = s.Id, AlbumName = s.Title }))),
            };
            rows.Add(new ListRow(icon, s.Title, s.Detail, chevron: true) { Clicked = open });
        }
        _suggestions.Clear();
        _suggestions.Add(Ui.Section(found.Count == 0 ? T("Поиск") : T("Подсказки"), rows.ToArray()));
        _explore.IsVisible = false;
        _suggestionsView.IsVisible = true;
    }
}
