using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Controls;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

public sealed partial class HomePage : Page
{
    private const int BirthdayHorizonDays = 30;

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;

    private ImmichClient? _widgetsLoadedFrom;
    private DateOnly _widgetsDay;
    private bool _widgetsFromLibrary;
    private int _statisticsVersion;

    public HomePage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        var name = FirstName(AppServices.Connection.User?.Name);
        Greeting.Text = GreetingFor(now.Hour) + (name is null ? "" : ", " + name);
        DateText.Text = Capitalize(today.ToString("dddd, d MMMM yyyy", RuCulture));

        var client = AppServices.Connection.Client;
        var hasLibrary = AppServices.Library.HasData;
        // Offline with a synced library everything still works, so only warn when there is nothing to show.
        ConnectionBar.IsOpen = client is null && !hasLibrary;
        if (client is null && !hasLibrary)
        {
            MemoriesBusy.IsActive = BirthdaysBusy.IsActive = false;
            ++_statisticsVersion;
            PhotosBusy.IsActive = false;
            PhotosBusy.Visibility = PhotoSummary.Visibility = PeopleSummary.Visibility = Visibility.Collapsed;
            return;
        }

        // The page is cached: returning from the viewer keeps widgets and scroll position.
        var tasks = new List<Task>();
        if (_widgetsLoadedFrom != client || _widgetsFromLibrary != hasLibrary || _widgetsDay != today)
        {
            _widgetsLoadedFrom = client;
            _widgetsFromLibrary = hasLibrary;
            _widgetsDay = today;
            tasks.Add(LoadMemoriesAsync(today));
            tasks.Add(LoadBirthdaysAsync(today));
        }
        if (!Timeline.IsShowing(TimelineQuery.AllPhotos))
            tasks.Add(Timeline.LoadAsync(TimelineQuery.AllPhotos));
        await Task.WhenAll(tasks);
    }

    private async Task LoadMemoriesAsync(DateOnly today)
    {
        MemoriesBusy.IsActive = true;
        try
        {
            var memories = await AppServices.Library.GetOnThisDayAsync(today);
            var cards = memories
                .Where(m => m.Assets.Count > 0)
                .Select(m => (Year: m.Data?.Year ?? m.Assets[0].LocalDateTime?.Year ?? today.Year, m.Assets))
                .OrderByDescending(m => m.Year)
                .Select(m => new MemoryCard(
                    m.Year,
                    F("{0} назад", Ru.Years(today.Year - m.Year)),
                    $"{m.Year} · {Ru.Photos(m.Assets.Count)}",
                    m.Assets.Select(a => a.Id).ToList()))
                .ToList();

            MemoriesList.ItemsSource = cards;
            foreach (var card in cards)
                card.Load();

            ShowEmpty(MemoriesEmpty, MemoriesEmptyText, cards.Count == 0,
                T("Сегодня воспоминаний нет. Immich собирает их ночной задачей — если библиотека загружена недавно, они появятся позже."));
        }
        catch (Exception ex)
        {
            ShowEmpty(MemoriesEmpty, MemoriesEmptyText, true, T("Не удалось загрузить воспоминания: ") + ex.Message);
        }
        finally
        {
            MemoriesBusy.IsActive = false;
            MemoriesList.Visibility = MemoriesEmpty.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            MemoriesDesk.Visibility = MemoriesEmpty.Visibility == Visibility.Collapsed
                && MemoriesList.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task LoadBirthdaysAsync(DateOnly today)
    {
        BirthdaysBusy.IsActive = true;
        try
        {
            var people = await AppServices.Library.GetPeopleAsync();
            var upcoming = Birthdays.Upcoming(people, today, BirthdayHorizonDays);
            var items = upcoming.Select(b => new BirthdayItem(b.Person.Id, b.Person.Name, Birthdays.Describe(b), b.DaysUntil == 0)).ToList();

            BirthdaysList.ItemsSource = items;
            foreach (var item in items)
                item.Load();

            var withBirthDate = people.Count(p => p.BirthDate is not null);
            ShowEmpty(BirthdaysEmpty, BirthdaysEmptyText, items.Count == 0, withBirthDate == 0
                ? T("Ни у кого из людей не указана дата рождения. Её можно задать в Immich на странице человека.")
                : F("В ближайшие {0} именинников нет.", Ru.Days(BirthdayHorizonDays)));
        }
        catch (Exception ex)
        {
            ShowEmpty(BirthdaysEmpty, BirthdaysEmptyText, true, T("Не удалось загрузить людей: ") + ex.Message);
        }
        finally
        {
            BirthdaysBusy.IsActive = false;
        }
    }

    private void GreetingPanel_SizeChanged(object sender, SizeChangedEventArgs e) =>
        StatisticsPanel.MaxWidth = e.NewSize.Width;

    private void Timeline_StateChanged(object? sender, TimelineState state)
    {
        PhotosBusy.IsActive = state.IsLoading;
        PhotosBusy.Visibility = Ui.Visible(state.IsLoading);
        PhotosError.Message = state.Error;
        PhotosError.IsOpen = state.Error is not null && AppServices.Connection.Client is not null;

        var version = ++_statisticsVersion;
        if (state.IsLoading || state.Error is not null)
        {
            PhotoSummary.Visibility = PeopleSummary.Visibility = Visibility.Collapsed;
            return;
        }

        var (count, firstYear, lastYear) = Timeline.GetPhotoStatistics();
        var years = firstYear == lastYear ? firstYear?.ToString(RuCulture) : $"{firstYear}–{lastYear}";
        PhotoSummary.Text = years is null ? Ru.Photos(count) : $"{Ru.Photos(count)} · {years}";
        PhotoSummary.Visibility = Visibility.Visible;
        _ = LoadPeopleSummaryAsync(version);
    }

    private async Task LoadPeopleSummaryAsync(int version)
    {
        if (!AppServices.Library.HasData)
        {
            PeopleSummary.Text = T("Топ людей появится после синхронизации библиотеки");
            PeopleSummary.Visibility = Visibility.Visible;
            return;
        }

        try
        {
            var people = await AppServices.Library.GetPeopleSummaryAsync(3, timelinePhotosOnly: true);
            if (version != _statisticsVersion)
                return;
            var named = people
                .Select(p => (Name: FirstName(p.Name), p.PhotoCount))
                .Where(p => p.Name is not null)
                .ToList();
            var counts = named.Select(p => $"{p.Name} {p.PhotoCount.ToString("N0", Lang.Culture)}");
            PeopleSummary.Text = named.Count == 0
                ? T("Топ людей появится, когда на фото будут отмечены люди с именами")
                : Lang.F("Топ-{0} · {1}", named.Count, string.Join(" · ", counts));
            PeopleSummary.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            App.Log($"Home people statistics: 0x{ex.HResult:X8}");
            if (version == _statisticsVersion)
                PeopleSummary.Visibility = Visibility.Collapsed;
        }
    }

    private static string? FirstName(string? name) =>
        name?.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static string GreetingFor(int hour) => hour switch
    {
        < 5 => T("Доброй ночи"),
        < 12 => T("Доброе утро"),
        < 18 => T("Добрый день"),
        _ => T("Добрый вечер"),
    };

    private static void ShowEmpty(FrameworkElement container, TextBlock text, bool show, string message)
    {
        text.Text = message;
        container.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], RuCulture) + s[1..];

    private void Timeline_PhotoInvoked(object? sender, ViewerArgs args) => Frame.Navigate(typeof(ViewerPage), args);

    // ---- "On this day" carousel arrows ----

    private ScrollViewer? _memoriesScroller;

    private void MemoriesList_Loaded(object sender, RoutedEventArgs e)
    {
        _memoriesScroller = VisualTree.FindDescendant<ScrollViewer>(MemoriesList);
        if (_memoriesScroller is null)
            return;
        _memoriesScroller.ViewChanged += (_, _) => UpdateMemoryArrows();
        _memoriesScroller.SizeChanged += (_, _) => UpdateMemoryArrows();
        _memoriesScroller.LayoutUpdated += (_, _) => UpdateMemoryArrows();
    }

    private void UpdateMemoryArrows()
    {
        if (_memoriesScroller is not { } sv)
            return;
        var prev = sv.HorizontalOffset > 1 ? Visibility.Visible : Visibility.Collapsed;
        var next = sv.HorizontalOffset < sv.ScrollableWidth - 1 ? Visibility.Visible : Visibility.Collapsed;
        if (MemoriesPrev.Visibility != prev) MemoriesPrev.Visibility = prev;
        if (MemoriesNext.Visibility != next) MemoriesNext.Visibility = next;
    }

    private void MemoriesPrev_Click(object sender, RoutedEventArgs e) => ScrollMemories(-1);

    private void MemoriesNext_Click(object sender, RoutedEventArgs e) => ScrollMemories(1);

    private void ScrollMemories(int direction)
    {
        if (_memoriesScroller is { } sv)
            sv.ChangeView(sv.HorizontalOffset + direction * sv.ViewportWidth * 0.8, null, null);
    }

    private void Memory_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MemoryCard card && MemoriesList.ItemsSource is IEnumerable<MemoryCard> cards)
            Frame.Navigate(typeof(ViewerPage), ViewerArgs.ForMemories(cards.Select(c => (c.Year, c.AssetIds)), card.AssetIds[0]));
    }

    private void MemoriesDesk_Click(object sender, RoutedEventArgs e)
    {
        if (MemoriesList.ItemsSource is IEnumerable<MemoryCard> cards)
            Frame.Navigate(typeof(DeskPage), new DeskArgs(cards.Select(c => (c.Year, c.AssetIds)).ToList(), 0));
    }

    private void Birthday_Click(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is BirthdayItem b)
            Frame.Navigate(typeof(TimelinePage), TimelineArgs.ForPerson(b.PersonId, b.Name));
    }

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(SettingsPage));

    private void AllBirthdays_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(BirthdaysPage));
}
