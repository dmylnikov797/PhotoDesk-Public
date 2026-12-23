using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// The "Библиотека" tab: quick tiles (favorites, archive, trash) and cards with live previews — the people,
/// places, this day in past years, the next birthday. Each opens its own screen.
/// </summary>
public sealed class LibraryPage : ContentPage
{
    private readonly Preview _people;
    private readonly Preview _places;
    private readonly Preview _memories;
    private readonly Preview _birthdays;
    private bool _loaded;

    public LibraryPage()
    {
        AppHeader.Attach(this, T("Библиотека"));
        _people = new Preview(T("Люди"), "people", round: true, () => Navigation.PushAsync(new PeoplePage()));
        _places = new Preview(T("Места"), "place", round: false, () => Navigation.PushAsync(new PlacesPage()));
        _memories = new Preview(T("В этот день"), "history", round: false, () => Navigation.PushAsync(new OnThisDayPage()));
        _birthdays = new Preview(T("Именинники"), "cake", round: true, () => Navigation.PushAsync(new BirthdaysPage()));

        var tiles = TwoColumns(
            Ui.Pill("heart", T("Избранное"), () => Navigation.PushAsync(AssetsPage.Favorites())),
            Ui.Pill("archive", T("Архив"), () => Navigation.PushAsync(AssetsPage.Archive())),
            Ui.Pill("trash", T("Корзина"), () => Navigation.PushAsync(AssetsPage.Trash())));
        tiles.RowSpacing = tiles.ColumnSpacing = Space.M;
        var cards = TwoColumns(_people, _places, _memories, _birthdays);
        cards.RowSpacing = cards.ColumnSpacing = Space.M;

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Space.L, Space.S, Space.L, Space.XL),
                Spacing = Space.L,
                Children = { tiles, cards },
            },
        };
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, async () => await LoadAsync());
    }

    private static Grid TwoColumns(params View[] views)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) } };
        for (var i = 0; i < views.Length; i++)
        {
            if (i % 2 == 0)
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            grid.Add(views[i], i % 2, i / 2);
        }
        return grid;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (!_loaded)
            await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (Phone.Db is not { HasData: true } db)
            return;
        _loaded = true;
        var (people, places, memories, birthday) = await Task.Run(() =>
        {
            var named = db.GetPeopleOverview().Where(p => !p.IsHidden && p.Name.Length > 0 && p.Photos > 0).OrderByDescending(p => p.Photos).ToList();
            var placeList = db.GetPlaces(4);
            var today = db.GetOnThisDay(DateTime.UtcNow).SelectMany(m => m.Assets).Select(a => a.Id).ToList();
            var next = Birthdays.Upcoming(db.GetPeople(), DateOnly.FromDateTime(DateTime.Now), 366).FirstOrDefault();
            return (named, placeList, today, next);
        });
        if (Handler is null)
            return;

        _people.Detail = people.Count == 0 ? T("Пока никого") : Ru.Count(people.Count, "человек", "человека", "человек", "person", "people"); // i18n: keep
        await _people.FillAsync(people.Take(4).Select(p => (p.Id, MediaKind.PersonFace)));

        _places.Detail = places.Count == 0 ? T("Нет снимков с местом") : string.Join(", ", places.Take(2).Select(p => p.City));
        await _places.FillAsync(places.Select(p => (p.CoverAssetId, MediaKind.Thumbnail)));

        _memories.Detail = memories.Count == 0 ? T("Сегодня воспоминаний нет") : Ru.Photos(memories.Count);
        await _memories.FillAsync(memories.Take(4).Select(id => (id, MediaKind.Thumbnail)));

        _birthdays.Detail = birthday is null ? T("Дни рождения не указаны") : $"{birthday.Person.Name} · {Birthdays.Describe(birthday)}";
        await _birthdays.FillAsync(birthday is null ? [] : [(birthday.Person.Id, MediaKind.PersonFace)]);
    }

    /// <summary>
    /// A card with a square preview — four pictures, or one big one, or the section's icon when there is nothing yet —
    /// and the title and a line under it, inside the card.
    /// </summary>
    private sealed class Preview : Border
    {
        private readonly Grid _pictures = new()
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Star) },
            ColumnSpacing = Space.S,
            RowSpacing = Space.S,
        };
        private readonly Label _detail = new Label { FontSize = TextSize.Small, LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 1 }
            .Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
        private readonly string _icon;
        private readonly bool _round;

        public Preview(string title, string icon, bool round, Func<Task> open)
        {
            _icon = icon;
            _round = round;
            _pictures.SizeChanged += (_, _) =>
            {
                if (_pictures.Width > 0 && Math.Abs(_pictures.HeightRequest - _pictures.Width) > 1)
                    _pictures.HeightRequest = _pictures.Width;
            };
            StrokeThickness = 0;
            Padding = new Thickness(Space.S, Space.S, Space.S, Space.M);
            StrokeShape = new RoundRectangle { CornerRadius = 20 };
            this.Paint(BackgroundColorProperty, Theme.SurfaceContainerHigh);
            Content = new VerticalStackLayout
            {
                Spacing = Space.XS,
                Children =
                {
                    _pictures,
                    new Label { Text = title, FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, Margin = new Thickness(Space.XS, Space.S, Space.XS, 0) }
                        .Paint(Label.TextColorProperty, Theme.OnSurface),
                    _detail.Also(d => d.Margin = new Thickness(Space.XS, 0)),
                },
            };
            this.OnTap(open);
            ShowIcon();
        }

        public string Detail
        {
            set => _detail.Text = value;
        }

        private void ShowIcon()
        {
            _pictures.Clear();
            var icon = Ui.ThemedIcon(_icon, 48).Also(i =>
            {
                i.HorizontalOptions = i.VerticalOptions = LayoutOptions.Center;
                i.Opacity = 0.7;
            });
            _pictures.Add(icon);
            Grid.SetColumnSpan(icon, 2);
            Grid.SetRowSpan(icon, 2);
        }

        /// <summary>Up to four pictures in a 2×2 square; a single one fills it.</summary>
        public async Task FillAsync(IEnumerable<(string Id, MediaKind Kind)> items)
        {
            var list = items.Take(4).ToList();
            if (list.Count == 0)
            {
                ShowIcon();
                return;
            }
            _pictures.Clear();
            var images = new List<Image>();
            for (var i = 0; i < list.Count; i++)
            {
                var image = new Image { Aspect = Aspect.AspectFill };
                var frame = new Border
                {
                    Content = image, StrokeThickness = 0,
                    StrokeShape = _round ? new Ellipse() : new RoundRectangle { CornerRadius = 12 },
                }.Also(Ui.Placeholder);
                _pictures.Add(frame, i % 2, i / 2);
                if (list.Count == 1)
                {
                    Grid.SetColumnSpan(frame, 2);
                    Grid.SetRowSpan(frame, 2);
                }
                images.Add(image);
            }
            for (var i = 0; i < list.Count; i++)
                images[i].Source = await Phone.ImageAsync(list[i].Id, list[i].Kind);
        }
    }
}
