using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A person in the list: face, name and how many photos.</summary>
public sealed class PersonItem(PersonInfo person) : Item
{
    private bool _requested;

    public PersonInfo Person { get; } = person;
    public string Name => Person.Name;
    public string Details => Person.FirstYear is { } first && Person.LastYear is { } last && first != last
        ? $"{Core.Ru.Photos(Person.Photos)} · {first}–{last}"
        : Core.Ru.Photos(Person.Photos);

    /// <summary>The face, fetched the first time the list shows the person.</summary>
    public ImageSource? Face
    {
        get
        {
            if (!_requested)
            {
                _requested = true;
                _ = LoadAsync();
            }
            return Picture;
        }
    }

    private async Task LoadAsync()
    {
        var face = await Phone.ImageAsync(Person.Id, MediaKind.PersonFace);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Picture = face;
            Changed(nameof(Face));
        });
    }
}

/// <summary>The people Immich recognised and named, most photographed first; a tap shows the person's photos.</summary>
public sealed class PeoplePage : ContentPage
{
    private readonly CollectionView _list = new()
    {
        SelectionMode = SelectionMode.Single,
        ItemsLayout = new GridItemsLayout(3, ItemsLayoutOrientation.Vertical),
    };
    private readonly RefreshView _refresh = new();
    private readonly SearchBar _search = new() { Placeholder = T("Найти по имени") };
    private readonly Label _empty = Ui.Text("", TextSize.Small, muted: true);
    private readonly EmptyState _state = new();
    private readonly ChipBar _sort = new(T("Часто на фото"), T("По имени"));
    private List<PersonItem> _all = [];

    public PeoplePage()
    {
        Title = T("Люди");
        _list.Header = new VerticalStackLayout
        {
            Padding = new Thickness(8, 4, 8, 8),
            Spacing = 6,
            Children = { _search, new ContentView { Padding = new Thickness(8, 0), Content = _sort }, new ContentView { Padding = new Thickness(8, 0), Content = _empty } },
        };
        _list.EmptyView = _state;
        _list.ItemTemplate = new DataTemplate(() =>
        {
            var face = new Image { Aspect = Aspect.AspectFill, WidthRequest = 92, HeightRequest = 92 };
            face.SetBinding(Image.SourceProperty, nameof(PersonItem.Face));
            var round = new Border
            {
                Content = face,
                WidthRequest = 92,
                HeightRequest = 92,
                StrokeThickness = 0,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 46 },
                HorizontalOptions = LayoutOptions.Center,
            }.Also(Ui.Placeholder);
            var name = new Label { FontSize = TextSize.Small, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation }
                .Paint(Label.TextColorProperty, Theme.OnSurface);
            name.SetBinding(Label.TextProperty, nameof(PersonItem.Name));
            var details = new Label { FontSize = TextSize.Caption, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.TailTruncation }
                .Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
            details.SetBinding(Label.TextProperty, nameof(PersonItem.Details));
            return new VerticalStackLayout { Padding = new Thickness(6, 8), Spacing = 4, Children = { round, name, details } };
        });
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is PersonItem item)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForPerson(item.Person));
            }
        };
        _search.TextChanged += (_, _) => Filter();
        _sort.Selected += _ => Filter();
        _refresh.Content = _list;
        _refresh.Command = new Command(async () =>
        {
            await Phone.SyncAsync();
            await LoadAsync();
            _refresh.IsRefreshing = false;
        });
        Content = _refresh;
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, async () => await LoadAsync());
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_all.Count == 0)
            await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Phone.Db is not { HasData: true } db)
        {
            _empty.IsVisible = false;
            _state.Busy(T("Библиотека загружается"), T("Люди появятся, как только библиотека придёт с сервера."));
            return;
        }
        var people = await Task.Run(db.GetPeopleOverview);
        if (Handler is null)
            return;
        _all = people.Where(p => !p.IsHidden && p.Name.Length > 0 && p.Photos > 0)
            .OrderByDescending(p => p.Photos).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(p => new PersonItem(p)).ToList();
        Filter();
    }

    private void Filter()
    {
        var text = _search.Text?.Trim() ?? "";
        var sorted = _sort.Index == 1 ? _all.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList() : _all;
        var shown = text.Length == 0 ? sorted : sorted.Where(p => p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        if (_all.Count == 0)
            _state.Show("people", T("Людей пока нет"), T("Immich узнаёт лица сам, а имена им дают в Immich или в PhotoDesk на компьютере."));
        else if (shown.Count == 0)
            _state.Show(null, T("Никого с таким именем"), T("Проверьте написание или поищите по части имени."));
        _empty.Text = _all.Count > 0 && text.Length == 0 ? F("Людей с именем: {0}. Нажмите, чтобы увидеть их фото.", _all.Count) : "";
        _empty.IsVisible = _empty.Text.Length > 0;
        _list.ItemsSource = shown;
    }
}
