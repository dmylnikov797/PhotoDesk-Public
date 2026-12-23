using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A birthday in the list.</summary>
public sealed class BirthdayItem(UpcomingBirthday birthday) : Item
{
    public UpcomingBirthday Birthday { get; } = birthday;
    public string Name => Birthday.Person.Name;
    public string When => Birthdays.Describe(Birthday);
    public bool IsToday => Birthday.DaysUntil == 0;
}

/// <summary>Upcoming birthdays of the people Immich knows (with a birth date), today first; a tap opens the person’s photos.</summary>
public sealed class BirthdaysPage : ContentPage
{
    private readonly CollectionView _list = new() { SelectionMode = SelectionMode.Single };
    private readonly RefreshView _refresh = new();
    private readonly Label _empty = Ui.Text("", TextSize.Small, muted: true);
    private readonly EmptyState _state = new();

    public BirthdaysPage()
    {
        Title = T("Именинники");
        _list.Header = new VerticalStackLayout
        {
            Padding = new Thickness(Space.L, Space.S),
            Children = { _empty },
        };
        _list.EmptyView = _state;
        _list.ItemTemplate = new DataTemplate(() =>
        {
            var name = new Label { FontSize = TextSize.Title, FontAttributes = FontAttributes.Bold }.Paint(Label.TextColorProperty, Theme.OnSurface);
            name.SetBinding(Label.TextProperty, nameof(BirthdayItem.Name));
            var when = new Label { FontSize = TextSize.Small }.Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
            when.SetBinding(Label.TextProperty, nameof(BirthdayItem.When));
            var today = new Label { Text = T("Сегодня день рождения"), FontSize = TextSize.Small, FontAttributes = FontAttributes.Bold }.Paint(Label.TextColorProperty, Theme.Primary);
            today.SetBinding(IsVisibleProperty, nameof(BirthdayItem.IsToday));
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 14,
            };
            row.Add(Ui.Round(64));
            row.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { name, when, today } }, 1);
            return new ContentView { Padding = new Thickness(Space.L, Space.XS), Content = Ui.Card(row) };
        });
        _list.SelectionChanged += async (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is BirthdayItem item)
            {
                _list.SelectedItem = null;
                await Navigation.PushAsync(AssetsPage.ForPerson(item.Birthday.Person.Id, item.Birthday.Person.Name));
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
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, async () => await LoadAsync());
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var db = Phone.Db;
        if (db is null || !db.HasData)
        {
            _empty.IsVisible = false;
            _state.Busy(T("Библиотека загружается"), T("Именинники появятся, как только библиотека придёт с сервера."));
            return;
        }
        var people = await Task.Run(db.GetPeople);
        if (Handler is null)
            return;
        var items = Birthdays.Upcoming(people, DateOnly.FromDateTime(DateTime.Now), 366).Select(b => new BirthdayItem(b)).ToList();
        if (items.Count == 0)
            _state.Show("cake", T("Дни рождения не указаны"), T("Их можно добавить людям в Immich или в PhotoDesk на компьютере."));
        _empty.Text = F("Ближайшие дни рождения: {0}. Нажмите, чтобы открыть фотографии.", items.Count);
        _empty.IsVisible = items.Count > 0;
        _list.ItemsSource = items;
        foreach (var item in items.Take(40))
            item.Picture = await Phone.ImageAsync(item.Birthday.Person.Id, MediaKind.PersonFace);
    }
}
