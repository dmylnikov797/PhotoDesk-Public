using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// Birthdays of the next three months as month calendars; each day shows the faces of the people celebrating.
/// A month takes at most five weeks: the one or two days that would start a sixth row move into the first row of the
/// next month (the empty cells before its 1st), as on wall calendars.
/// </summary>
public sealed partial class BirthdaysPage : Page
{
    private const int MonthsAhead = 3;
    private const int FacesPerDay = 2;
    private const double MonthMinWidth = 420;
    private const int Weeks = 5;
    private const double DayHeight = 78;

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;
    private static readonly string[] WeekDays = [T("Пн"), T("Вт"), T("Ср"), T("Чт"), T("Пт"), T("Сб"), T("Вс")];
    private static readonly string[] ShortMonths = [T("янв"), T("фев"), T("мар"), T("апр"), T("мая"), T("июн"), T("июл"), T("авг"), T("сен"), T("окт"), T("ноя"), T("дек")];

    private readonly List<FrameworkElement> _monthCards = [];
    private int _columns;

    public BirthdaysPage()
    {
        InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var until = today.AddMonths(MonthsAhead);
        RangeText.Text = F("С {0} по {1}", today.ToString("d MMMM", RuCulture), until.ToString("d MMMM yyyy", RuCulture));
        try
        {
            var people = await AppServices.Library.GetPeopleAsync();
            var upcoming = Birthdays.Upcoming(people, today, Birthdays.DaysAhead(today, MonthsAhead));
            var byDay = upcoming.GroupBy(b => b.Date).ToDictionary(g => g.Key, g => g.ToList());

            _monthCards.Clear();
            var firstMonth = new DateOnly(today.Year, today.Month, 1);
            var months = new List<DateOnly>();
            for (var m = 0; m <= MonthsAhead; m++)
            {
                var month = firstMonth.AddMonths(m);
                if (month > until)
                    break;
                // The last month only matters if the range reaches into it with birthdays.
                if (m == MonthsAhead && !byDay.Keys.Any(d => d.Year == month.Year && d.Month == month.Month))
                    break;
                months.Add(month);
            }
            List<DateOnly> carried = [];
            for (var i = 0; i < months.Count; i++)
            {
                var (card, overflow) = BuildMonth(months[i], carried, isLast: i == months.Count - 1, today, until, byDay);
                _monthCards.Add(card);
                carried = overflow;
            }
            _columns = 0;
            ArrangeMonths();

            CountText.Text = upcoming.Count.ToString(RuCulture);
            CountPill.Visibility = Ui.Visible(upcoming.Count > 0);
            if (upcoming.Count == 0)
                ShowMessage(InfoBarSeverity.Informational, people.Any(p => p.BirthDate is not null)
                    ? T("В ближайшие три месяца дней рождения нет.")
                    : T("Ни у кого из людей не указана дата рождения. Её можно задать в Immich на странице человека."));
        }
        catch (Exception ex)
        {
            ShowMessage(InfoBarSeverity.Error, T("Не удалось загрузить людей: ") + ex.Message);
        }
        finally
        {
            Busy.IsActive = false;
        }
    }

    // ---- Layout: 1–3 calendars per row ----

    private void CalendarHost_SizeChanged(object sender, SizeChangedEventArgs e) => ArrangeMonths();

    private void ArrangeMonths()
    {
        var columns = Math.Clamp((int)(CalendarHost.ActualWidth / MonthMinWidth), 1, 3);
        if (columns == _columns && CalendarHost.Children.Count == _monthCards.Count)
            return;
        _columns = columns;
        CalendarHost.Children.Clear();
        CalendarHost.ColumnDefinitions.Clear();
        CalendarHost.RowDefinitions.Clear();
        for (var c = 0; c < columns; c++)
            CalendarHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < _monthCards.Count; i++)
        {
            if (i % columns == 0)
                CalendarHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(_monthCards[i], i % columns);
            Grid.SetRow(_monthCards[i], i / columns);
            CalendarHost.Children.Add(_monthCards[i]);
        }
    }

    // ---- One month ----

    /// <param name="carried">Days moved over from the previous month's sixth row.</param>
    /// <returns>The card and the days that go to the next month (none for the last one, which keeps them in its first row).</returns>
    private (FrameworkElement Card, List<DateOnly> Overflow) BuildMonth(
        DateOnly month, List<DateOnly> carried, bool isLast, DateOnly today, DateOnly until, Dictionary<DateOnly, List<UpcomingBirthday>> byDay)
    {
        var title = month.ToString("MMMM yyyy", RuCulture);
        var count = byDay.Where(kv => kv.Key.Year == month.Year && kv.Key.Month == month.Month).Sum(kv => kv.Value.Count);

        var panel = new StackPanel { Spacing = 10 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new TextBlock { Text = char.ToUpper(title[0], RuCulture) + title[1..], Style = Res("SubtitleTextBlockStyle") });
        if (count > 0)
        {
            header.Children.Add(new Border
            {
                Style = Res("PillStyle"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "🎂 " + count, Style = Res("CaptionTextBlockStyle") },
            });
        }
        panel.Children.Add(header);

        var grid = new Grid();
        for (var c = 0; c < 7; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < 7; c++)
        {
            var weekday = new TextBlock
            {
                Text = WeekDays[c],
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 6),
                Style = Res("CaptionTextBlockStyle"),
                Foreground = Brush(c >= 5 ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"),
            };
            Grid.SetColumn(weekday, c);
            grid.Children.Add(weekday);
        }
        for (var w = 0; w < Weeks; w++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DayHeight) });

        var offset = ((int)month.DayOfWeek + 6) % 7; // Monday first
        var days = DateTime.DaysInMonth(month.Year, month.Month);
        var cells = new Dictionary<int, DateOnly>();
        var overflow = new List<DateOnly>();
        for (var d = 1; d <= days; d++)
        {
            var date = new DateOnly(month.Year, month.Month, d);
            var index = offset + d - 1;
            if (index < Weeks * 7)
                cells[index] = date;
            else
                overflow.Add(date);
        }
        // The days before the 1st sit in the first row on their own weekdays, which are exactly the empty cells there.
        foreach (var date in carried)
            cells[((int)date.DayOfWeek + 6) % 7] = date;
        if (isLast)
        {
            foreach (var date in overflow)
                cells[((int)date.DayOfWeek + 6) % 7] = date;
            overflow = [];
        }

        // Thin lines between days and between weeks, none around the month.
        var line = Brush("DividerStrokeColorDefaultBrush");
        for (var index = 0; index < Weeks * 7; index++)
        {
            var (row, column) = (index / 7, index % 7);
            var slot = new Border
            {
                BorderBrush = line,
                BorderThickness = new Thickness(0, 0, column < 6 ? 1 : 0, row < Weeks - 1 ? 1 : 0),
                Child = cells.TryGetValue(index, out var date)
                    ? BuildDay(date, otherMonth: date.Month != month.Month, today, until, byDay.GetValueOrDefault(date))
                    : null,
            };
            Grid.SetColumn(slot, column);
            Grid.SetRow(slot, 1 + row);
            grid.Children.Add(slot);
        }
        panel.Children.Add(grid);

        return (new Border { Style = Res("CardStyle"), Child = panel, VerticalAlignment = VerticalAlignment.Top }, overflow);
    }

    private FrameworkElement BuildDay(DateOnly date, bool otherMonth, DateOnly today, DateOnly until, List<UpcomingBirthday>? birthdays)
    {
        var outside = date < today || date > until;
        var isToday = date == today;
        var cell = new Grid
        {
            Margin = new Thickness(3),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            // A day moved over from the previous month gets a grey tint and its month's name.
            Background = otherMonth || birthdays is not null
                ? Brush("SubtleFillColorSecondaryBrush")
                : Brush("SubtleFillColorTransparentBrush"),
            Opacity = outside ? 0.4 : 1,
        };

        var number = new TextBlock
        {
            Text = date.Day.ToString(RuCulture) + (otherMonth ? " " + ShortMonths[date.Month - 1] : ""),
            FontSize = 12,
            FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = Brush(isToday ? "TextOnAccentFillColorPrimaryBrush" : otherMonth ? "TextFillColorTertiaryBrush" : "TextFillColorSecondaryBrush"),
        };
        cell.Children.Add(isToday
            ? new Border
            {
                Background = Brush("AccentFillColorDefaultBrush"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = number,
            }
            : number);

        if (birthdays is { Count: > 0 })
        {
            var faces = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = -8, // slightly overlapping, like avatar stacks
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 2),
            };
            foreach (var b in birthdays.Take(FacesPerDay))
                faces.Children.Add(BuildFace(b));
            if (birthdays.Count > FacesPerDay)
            {
                faces.Children.Add(new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
                    Background = Brush("AccentFillColorDefaultBrush"),
                    Child = new TextBlock
                    {
                        Text = "+" + (birthdays.Count - FacesPerDay), FontSize = 12, FontWeight = FontWeights.SemiBold,
                        Foreground = Brush("TextOnAccentFillColorPrimaryBrush"),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    },
                });
            }
            cell.Children.Add(faces);
            ToolTipService.SetToolTip(cell, string.Join("\n", birthdays.Select(b => $"{b.Person.Name} — {Birthdays.Describe(b)}")));
        }
        return cell;
    }

    private Button BuildFace(UpcomingBirthday b)
    {
        var picture = new PersonPicture { Width = 40, Height = 40, DisplayName = b.Person.Name };
        _ = LoadFaceAsync(picture, b.Person.Id);
        var button = new Button
        {
            Content = picture,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(2),
            BorderBrush = Brush("CardBackgroundFillColorDefaultBrush"),
            Background = Brush("SubtleFillColorTransparentBrush"),
        };
        ToolTipService.SetToolTip(button, $"{b.Person.Name}\n{Birthdays.Describe(b)}");
        button.Click += (_, _) => Frame.Navigate(typeof(TimelinePage), TimelineArgs.ForPerson(b.Person.Id, b.Person.Name));
        return button;
    }

    private static async Task LoadFaceAsync(PersonPicture picture, string personId) =>
        picture.ProfilePicture = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(personId, MediaKind.PersonFace), 96);

    private static Style Res(string key) => (Style)Application.Current.Resources[key];

    private static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    private void ShowMessage(InfoBarSeverity severity, string text)
    {
        MessageBar.Severity = severity;
        MessageBar.Message = text;
        MessageBar.IsOpen = true;
    }
}
