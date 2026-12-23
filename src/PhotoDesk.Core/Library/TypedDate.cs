using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoDesk.Core.Library;

/// <summary>How much of a typed date is known.</summary>
public enum DatePrecision { Year, Month, Day, Time }

/// <summary>
/// A date typed by hand: "12.06.1987", "12.06.87", "1987-06-12", "12 июня 1987", "июнь 1987", "06.1987", "1987",
/// with an optional time "14:30". What isn't given is filled the way old prints are placed in the timeline:
/// a year → 1 July, a month → the 15th, a day → noon.
/// </summary>
public static partial class TypedDate
{
    private static readonly string[] MonthStems = ["янв", "фев", "мар", "апр", "ма", "июн", "июл", "авг", "сен", "окт", "ноя", "дек"]; // i18n: keep
    private static readonly string[] EnglishMonths = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    public static bool TryParse(string? dateText, string? timeText, out DateTime value, out DatePrecision precision)
    {
        value = default;
        precision = DatePrecision.Year;
        var text = (dateText ?? "").Trim().ToLowerInvariant().Replace('ё', 'е').TrimEnd('г', '.', ' ');
        if (text.Length == 0)
            return false;

        int year, month = 0, day = 0;
        Match m;
        if ((m = Iso().Match(text)).Success)
            (year, month, day) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        else if ((m = DayMonthYear().Match(text)).Success)
            (day, month, year) = (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), Year(m.Groups[3].Value));
        else if ((m = MonthYear().Match(text)).Success)
            (month, year) = (int.Parse(m.Groups[1].Value), Year(m.Groups[2].Value));
        else if ((m = Worded().Match(text)).Success)
        {
            month = Month(m.Groups[2].Value);
            if (month == 0)
                return false;
            day = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0;
            year = Year(m.Groups[3].Value);
        }
        else if ((m = YearOnly().Match(text)).Success)
            year = int.Parse(m.Groups[1].Value);
        else
            return false;

        if (year < 1800 || year > 2100 || month is < 0 or > 12 || day < 0 || (day > 0 && month == 0))
            return false;
        if (day > 0 && day > DateTime.DaysInMonth(year, month))
            return false;

        var time = TimeSpan.FromHours(12);
        var hasTime = false;
        if (day > 0 && !string.IsNullOrWhiteSpace(timeText))
        {
            if (TimeOfDay().Match(timeText.Trim()) is not { Success: true } t)
                return false;
            var (h, min) = (int.Parse(t.Groups[1].Value), int.Parse(t.Groups[2].Value));
            if (h > 23 || min > 59)
                return false;
            time = new TimeSpan(h, min, 0);
            hasTime = true;
        }

        (value, precision) = (month, day) switch
        {
            (0, _) => (new DateTime(year, 7, 1, 12, 0, 0), DatePrecision.Year),
            (_, 0) => (new DateTime(year, month, 15, 12, 0, 0), DatePrecision.Month),
            _ => (new DateTime(year, month, day) + time, hasTime ? DatePrecision.Time : DatePrecision.Day),
        };
        return true;
    }

    /// <summary>The date as it would be typed back: "12.06.1987" / "06.1987" / "1987".</summary>
    public static string Format(DateTime value, DatePrecision precision) => precision switch
    {
        DatePrecision.Year => value.ToString("yyyy", CultureInfo.InvariantCulture),
        DatePrecision.Month => value.ToString("MM.yyyy", CultureInfo.InvariantCulture),
        _ => value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
    };

    // Two-digit years: up to this year's → 20xx, otherwise 19xx ("87" → 1987, "15" → 2015).
    private static int Year(string text) =>
        text.Length == 2 ? (int.Parse(text) <= DateTime.Now.Year % 100 ? 2000 : 1900) + int.Parse(text) : int.Parse(text);

    private static int Month(string word)
    {
        // "май"/"мая" vs "март"/"марта": "мар" first, then "ма".
        if (word.StartsWith("мар", StringComparison.Ordinal)) // i18n: keep
            return 3;
        if (word.Length >= 3 && Array.IndexOf(EnglishMonths, word[..3]) is >= 0 and var english)
            return english + 1;
        for (var i = 0; i < MonthStems.Length; i++)
            if (word.StartsWith(MonthStems[i], StringComparison.Ordinal))
                return i + 1;
        return 0;
    }

    [GeneratedRegex(@"^(\d{4})[-./](\d{1,2})[-./](\d{1,2})$")]
    private static partial Regex Iso();

    [GeneratedRegex(@"^(\d{1,2})[-./ ](\d{1,2})[-./ ](\d{4}|\d{2})$")]
    private static partial Regex DayMonthYear();

    [GeneratedRegex(@"^(\d{1,2})[-./ ](\d{4})$")]
    private static partial Regex MonthYear();

    [GeneratedRegex(@"^(?:(\d{1,2})\s+)?([а-яa-z]+)\.?,?\s+(\d{4})$")]
    private static partial Regex Worded();

    [GeneratedRegex(@"^(\d{4})$")]
    private static partial Regex YearOnly();

    [GeneratedRegex(@"^(\d{1,2})[:.](\d{2})$")]
    private static partial Regex TimeOfDay();
}
