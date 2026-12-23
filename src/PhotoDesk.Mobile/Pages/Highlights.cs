using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// The strip at the top of the timeline, scrolling sideways: today's birthdays first (a tap opens the person’s photos), then
/// this day in past years — "5 лет назад", one card a year (a tap starts the viewer at that year), then the birthdays of the
/// coming week. Hidden when there is nothing to show; rebuilt when the day or the library changes.
/// </summary>
public sealed class Highlights : ContentView
{
    private const double CardWidth = 140;
    private const double CardHeight = 190;
    private readonly HorizontalStackLayout _cards = new() { Spacing = Space.S };
    private readonly ContentPage _page;
    private DateOnly _shownFor;
    private readonly SemaphoreSlim _loadGate = new(1);
    private bool _wasOnline;

    public Highlights(ContentPage page)
    {
        _page = page;
        IsVisible = false;
        Padding = new Thickness(0, Space.S, 0, Space.XS);
        Content = new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            Content = _cards.Also(c => c.Padding = new Thickness(Space.M, 0)),
        };
        _wasOnline = !Phone.IsOffline;
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, async () => await LoadAsync(force: true));
        this.WhileLoaded(h => Phone.StatusChanged += h, h => Phone.StatusChanged -= h, async () =>
        {
            var online = !Phone.IsOffline;
            var connected = online && !_wasOnline;
            _wasOnline = online;
            if (connected || _shownFor == default)
                await LoadAsync(force: connected);
        });
    }

    /// <summary>Builds the cards; again only when the day changed or <paramref name="force"/>.</summary>
    public async Task LoadAsync(bool force = false)
    {
        await _loadGate.WaitAsync();
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            if ((!force && _shownFor == today) || Phone.Db is not { HasData: true } db)
                return;
            var (birthdays, years) = await Task.Run(() =>
            {
                var upcoming = Birthdays.Upcoming(db.GetPeople(), today, 7);
                var thisYear = DateTime.Now.Year;
                var memories = db.GetOnThisDay(DateTime.UtcNow)
                    .Where(m => m.Assets.Count > 0 && m.Data?.Year is { } y && y < thisYear)
                    .GroupBy(m => m.Data!.Year!.Value)
                    .OrderByDescending(g => g.Key)
                    .Select(g => (Year: g.Key, Ids: g.SelectMany(m => m.Assets).Select(a => a.Id).Distinct().ToList()))
                    .ToList();
                return (upcoming, memories);
            });
            if (Handler is null)
                return;
            _shownFor = today;
            _cards.Clear();
            var memoryIds = years.SelectMany(y => y.Ids).Distinct().ToList();
            foreach (var b in birthdays.Where(b => b.DaysUntil == 0))
                _cards.Add(BirthdayCard(b));
            foreach (var (year, ids) in years)
                _cards.Add(MemoryCard(year, ids, memoryIds));
            foreach (var b in birthdays.Where(b => b.DaysUntil > 0))
                _cards.Add(BirthdayCard(b));
            IsVisible = _cards.Count > 0;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    // ---- Cards ----

    private View MemoryCard(int year, List<string> ids, IReadOnlyList<string> memoryIds)
    {
        var ago = DateTime.Now.Year - year;
        var card = Card(ids[0], MediaKind.Thumbnail,
            F("{0} назад", Ru.Years(ago)),
            $"{year} · {Ru.Photos(ids.Count)}",
            badge: null);
        return card.OnTap(() => OnThisDayPage.OpenAsync(_page.Navigation, memoryIds, ids[0]));
    }

    private View BirthdayCard(UpcomingBirthday b)
    {
        var when = b.DaysUntil switch
        {
            0 => T("Сегодня"),
            1 => T("Завтра"),
            _ => F("Через {0}", Ru.Days(b.DaysUntil)),
        };
        var age = b.Age > 0 ? F("исполняется {0}", Ru.Years(b.Age)) : T("день рождения");
        var card = Card(b.Person.Id, MediaKind.PersonFace, b.Person.Name, $"{when} · {age}", badge: b.DaysUntil == 0 ? T("Именинник") : when);
        return card.OnTap(() => _page.Navigation.PushAsync(AssetsPage.ForPerson(b.Person.Id, b.Person.Name)));
    }

    /// <summary>A photo card: the picture, a shade at the bottom, a title and a line on it; a badge in the corner.</summary>
    private static Border Card(string imageId, MediaKind kind, string title, string detail, string? badge)
    {
        var image = new Image { Aspect = Aspect.AspectFill };
        _ = LoadImageAsync(image, imageId, kind);
        var shade = new BoxView
        {
            Background = new LinearGradientBrush(
                [new GradientStop(Colors.Transparent, 0.35f), new GradientStop(Color.FromArgb("#B3000000"), 1)], new Point(0, 0), new Point(0, 1)),
        };
        var text = new VerticalStackLayout
        {
            Padding = new Thickness(Space.M),
            Spacing = 2,
            VerticalOptions = LayoutOptions.End,
            Children =
            {
                new Label { Text = title, TextColor = Colors.White, FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation },
                new Label { Text = detail, TextColor = Color.FromArgb("#E6FFFFFF"), FontSize = TextSize.Caption, MaxLines = 2, LineBreakMode = LineBreakMode.TailTruncation },
            },
        };
        var layers = new Grid { Children = { image, shade, text } };
        if (badge is not null)
        {
            var pill = new Border
            {
                StrokeThickness = 0, Padding = new Thickness(Space.S, Space.XS), Margin = new Thickness(Space.S),
                HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.Start,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                Content = new HorizontalStackLayout
                {
                    Spacing = Space.XS,
                    Children =
                    {
                        new Image { Source = "ic_cake_w.png", WidthRequest = 14, HeightRequest = 14, VerticalOptions = LayoutOptions.Center },
                        new Label { Text = badge, TextColor = Colors.White, FontSize = TextSize.Caption, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center },
                    },
                },
            }.Paint(BackgroundColorProperty, Theme.Brand);
            layers.Add(pill);
        }
        return new Border
        {
            Content = layers, WidthRequest = CardWidth, HeightRequest = CardHeight, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 20 },
        }.Also(Ui.Placeholder);
    }

    private static async Task LoadImageAsync(Image image, string id, MediaKind kind) =>
        image.Source = await Phone.ImageAsync(id, kind);
}
