using PhotoDesk.Core.Immich;

namespace PhotoDesk.Core;

public sealed record UpcomingBirthday(PersonDto Person, DateOnly Date, int DaysUntil, int Age);

public static class Birthdays
{
    /// <summary>People whose birthday falls within the next <paramref name="days"/> days, today first.</summary>
    public static List<UpcomingBirthday> Upcoming(IEnumerable<PersonDto> people, DateOnly today, int days)
    {
        var result = new List<UpcomingBirthday>();
        foreach (var p in people)
        {
            if (p.BirthDate is not { } birth || string.IsNullOrWhiteSpace(p.Name) || p.IsHidden)
                continue;

            var next = OnYear(birth, today.Year);
            if (next < today)
                next = OnYear(birth, today.Year + 1);

            var until = next.DayNumber - today.DayNumber;
            if (until <= days)
                result.Add(new UpcomingBirthday(p, next, until, next.Year - birth.Year));
        }
        return result.OrderBy(b => b.DaysUntil).ThenBy(b => b.Person.Name).ToList();
    }

    /// <summary>"Сегодня · исполняется 46 лет", "Завтра, 8 ноября · …", "Через 7 дней, 8 ноября · …" (or in English).</summary>
    public static string Describe(UpcomingBirthday b)
    {
        var date = b.Date.ToString(Lang.IsRussian ? "d MMMM" : "MMMM d", Lang.Culture);
        var age = b.Age > 0 ? Lang.F(" · исполняется {0}", Ru.Years(b.Age)) : "";
        return b.DaysUntil switch
        {
            0 => Lang.T("Сегодня") + age,
            1 => Lang.F("Завтра, {0}", date) + age,
            _ => Lang.F("Через {0}, {1}", Ru.Days(b.DaysUntil), date) + age,
        };
    }

    /// <summary>Days from <paramref name="today"/> to the same date <paramref name="months"/> months later.</summary>
    public static int DaysAhead(DateOnly today, int months) => today.AddMonths(months).DayNumber - today.DayNumber;

    // 29 February birthdays are celebrated on 28 February in non-leap years.
    private static DateOnly OnYear(DateOnly birth, int year) =>
        new(year, birth.Month, Math.Min(birth.Day, DateTime.DaysInMonth(year, birth.Month)));
}

/// <summary>Counted words in the interface language: "5 лет" / "5 years", "1 фото" / "1 photo".</summary>
public static class Ru
{
    public static string Plural(int n, string one, string few, string many)
    {
        n = Math.Abs(n) % 100;
        var last = n % 10;
        if (n is > 10 and < 20) return many;
        if (last is > 1 and < 5) return few;
        return last == 1 ? one : many;
    }

    /// <summary>"5 лет" in Russian, "5 years" in English.</summary>
    public static string Count(int n, string one, string few, string many, string english, string englishPlural) =>
        Lang.IsRussian
            ? $"{n.ToString("N0", Lang.Culture)} {Plural(n, one, few, many)}"
            : $"{n.ToString("N0", Lang.Culture)} {(n == 1 ? english : englishPlural)}";

    public static string Years(int n) => Count(n, "год", "года", "лет", "year", "years"); // i18n: keep

    public static string Days(int n) => Count(n, "день", "дня", "дней", "day", "days"); // i18n: keep

    public static string Photos(int n) => Count(n, "фото", "фото", "фото", "photo", "photos"); // i18n: keep

    public static string Videos(int n) => Count(n, "видео", "видео", "видео", "video", "videos"); // i18n: keep

    public static string Files(int n) => Count(n, "файл", "файла", "файлов", "file", "files"); // i18n: keep
}
