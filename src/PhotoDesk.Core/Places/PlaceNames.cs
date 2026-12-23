using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PhotoDesk.Core.Places;

/// <summary>
/// Russian names of places. Immich names cities from GeoNames, where Russian towns are written in Latin letters
/// ("Naberezhnyye Chelny", "Chistopol’"). Shown names come, in this order, from: the names looked up in OpenStreetMap
/// (kept in a local file), a small dictionary of well-known places, the Latin spelling
/// turned back into Cyrillic for Russia and its neighbours. Everything else stays as Immich wrote it.
/// Only for showing: searches and filters keep Immich's own names.
/// </summary>
public static class PlaceNames
{
    private static readonly object Lock = new();
    private static Dictionary<string, Entry> _cache = [];
    private static string? _path;

    public sealed record Entry(string? City, string? Country);

    /// <summary>Where the names looked up online are kept (call once at start).</summary>
    public static void Load(string path)
    {
        lock (Lock)
        {
            _path = path;
            try
            {
                _cache = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? [] : [];
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                _cache = [];
            }
        }
    }

    public static string Key(string? country, string? city) => $"{country}|{city}";

    public static bool IsKnown(string? country, string? city)
    {
        lock (Lock)
            return _cache.ContainsKey(Key(country, city));
    }

    public static void Remember(string? country, string? city, Entry entry)
    {
        lock (Lock)
        {
            _cache[Key(country, city)] = entry;
            if (_path is null)
                return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, JsonSerializer.Serialize(_cache, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The city as it is shown ("Набережные Челны").</summary>
    public static string City(string? city, string? country)
    {
        if (string.IsNullOrWhiteSpace(city))
            return city ?? "";
        if (!Lang.IsRussian)
            return city;
        // The dictionary first: its spelling is the usual one ("Шарм-эш-Шейх").
        if (KnownCities.TryGetValue(city, out var dictionary))
            return dictionary;
        lock (Lock)
        {
            if (_cache.TryGetValue(Key(country, city), out var e) && !string.IsNullOrEmpty(e.City))
                return e.City;
            // Without the country (a plain list of cities): the one the city was looked up with.
            if (country is null)
                foreach (var pair in _cache)
                    if (pair.Key.EndsWith("|" + city, StringComparison.Ordinal))
                    {
                        if (!string.IsNullOrEmpty(pair.Value.City))
                            return pair.Value.City;
                        country = pair.Key[..pair.Key.IndexOf('|')];
                        break;
                    }
        }
        if (KnownCities.TryGetValue(city, out var known))
            return known;
        return IsCyrillicCountry(country) ? Cyrillic(city) : city;
    }

    /// <summary>The country as it is shown ("Россия").</summary>
    public static string Country(string? country)
    {
        if (string.IsNullOrWhiteSpace(country) || !Lang.IsRussian)
            return country ?? "";
        lock (Lock)
            foreach (var e in _cache)
                if (e.Key.StartsWith(country + "|", StringComparison.Ordinal) && !string.IsNullOrEmpty(e.Value.Country))
                    return e.Value.Country;
        return Countries.TryGetValue(country, out var ru) ? ru : country;
    }

    /// <summary>"Казань, Россия" — the parts that are there.</summary>
    public static string Join(string? city, string? state, string? country) =>
        string.Join(", ", new[] { City(city, country), state, Country(country) }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static bool IsCyrillicCountry(string? country) =>
        country is "Russia" or "Belarus" or "Kazakhstan" or "Kyrgyzstan" or "Ukraine";

    // ---- Latin back to Cyrillic (BGN/PCGN, the romanisation GeoNames uses for Russian) ----

    private static readonly (string Lat, string Cyr)[] Multi =
    [
        ("shch", "щ"), ("yye", "ые"), ("iye", "ие"), ("zh", "ж"), ("kh", "х"), ("ts", "ц"), ("ch", "ч"), ("sh", "ш"),
        ("yu", "ю"), ("ya", "я"), ("yë", "ё"), ("ë", "ё"),
    ];

    private static readonly Dictionary<char, string> Single = new()
    {
        ['a'] = "а", ['b'] = "б", ['v'] = "в", ['g'] = "г", ['d'] = "д", ['e'] = "е", ['z'] = "з", ['i'] = "и", ['k'] = "к",
        ['l'] = "л", ['m'] = "м", ['n'] = "н", ['o'] = "о", ['p'] = "п", ['r'] = "р", ['s'] = "с", ['t'] = "т", ['u'] = "у",
        ['f'] = "ф", ['h'] = "х", ['c'] = "к", ['w'] = "в", ['x'] = "кс", ['q'] = "к", ['j'] = "дж",
    };

    private const string Vowels = "aeiouyаеёиоуыэюя";

    public static string Cyrillic(string latin)
    {
        var sb = new StringBuilder();
        var word = new StringBuilder();
        void Flush()
        {
            if (word.Length > 0)
                sb.Append(Word(word.ToString()));
            word.Clear();
        }
        foreach (var ch in latin)
        {
            if (char.IsLetter(ch) || ch is '’' or '\'' or 'ʼ' or '"')
                word.Append(ch);
            else
            {
                Flush();
                sb.Append(ch);
            }
        }
        Flush();
        return sb.ToString();
    }

    private static string Word(string word)
    {
        if (word.Any(c => c >= 'а' && c <= 'я' || c >= 'А' && c <= 'Я'))
            return word;
        var capital = char.IsUpper(word[0]);
        var w = word.ToLowerInvariant().Replace('’', 'ь').Replace('\'', 'ь').Replace('ʼ', 'ь').Replace('"', 'ъ');
        // Endings: -iy, -yy, -oy (adjectives), -pol (…поль, the soft sign is often dropped).
        string ending = "";
        if (w.EndsWith("iy")) { ending = "ий"; w = w[..^2]; }
        else if (w.EndsWith("yy")) { ending = "ый"; w = w[..^2]; }
        else if (w.EndsWith("oy")) { ending = "ой"; w = w[..^2]; }
        else if (w.EndsWith("pol")) { ending = "поль"; w = w[..^3]; }

        var sb = new StringBuilder();
        var i = 0;
        while (i < w.Length)
        {
            var prev = sb.Length > 0 ? sb[^1] : ' ';
            var atStart = sb.Length == 0;
            var afterVowel = atStart || Vowels.Contains(prev) || prev is 'ь' or 'ъ';
            if (w[i] == 'y' && i + 1 < w.Length && w[i + 1] == 'o')
            {
                sb.Append(atStart ? "йо" : afterVowel ? "ё" : "ё");
                i += 2;
                continue;
            }
            if (w[i] == 'y' && i + 1 < w.Length && w[i + 1] == 'e')
            {
                sb.Append("е");
                i += 2;
                continue;
            }
            var multi = Multi.FirstOrDefault(m => string.CompareOrdinal(w, i, m.Lat, 0, m.Lat.Length) == 0);
            if (multi.Lat is not null)
            {
                sb.Append(multi.Cyr);
                i += multi.Lat.Length;
                continue;
            }
            var c = w[i];
            if (c == 'y')
                sb.Append(afterVowel && !atStart ? "й" : "ы");
            else if (c == 'e' && atStart)
                sb.Append('э');
            else if (c is 'ь' or 'ъ')
                sb.Append(c);
            else
                sb.Append(Single.TryGetValue(c, out var s) ? s : c.ToString());
            i++;
        }
        sb.Append(ending);
        var result = sb.ToString();
        return capital && result.Length > 0 ? char.ToUpper(result[0], CultureInfo.GetCultureInfo("ru-RU")) + result[1..] : result;
    }

    // ---- Dictionaries ----

    private static readonly Dictionary<string, string> KnownCities = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Moscow"] = "Москва", ["Saint Petersburg"] = "Санкт-Петербург", ["St Petersburg"] = "Санкт-Петербург", ["Kazan"] = "Казань",
        ["Perm"] = "Пермь", ["Tver"] = "Тверь", ["Ryazan"] = "Рязань", ["Yaroslavl"] = "Ярославль", ["Tyumen"] = "Тюмень",
        ["Rostov-on-Don"] = "Ростов-на-Дону", ["Togliatti"] = "Тольятти", ["Tolyatti"] = "Тольятти", ["Nalchik"] = "Нальчик",
        ["Ulyanovsk"] = "Ульяновск", ["Yekaterinburg"] = "Екатеринбург", ["Kemerovo"] = "Кемерово", ["Nizhniy Novgorod"] = "Нижний Новгород",
        ["Kazan’"] = "Казань", ["Perm’"] = "Пермь", ["Tver’"] = "Тверь", ["Ryazan’"] = "Рязань", ["Yaroslavl’"] = "Ярославль",
        ["Sevastopol"] = "Севастополь", ["Simferopol"] = "Симферополь", ["Yalta"] = "Ялта", ["Minsk"] = "Минск", ["Kyiv"] = "Киев",
        ["Kiev"] = "Киев", ["Almaty"] = "Алматы", ["Astana"] = "Астана", ["Bishkek"] = "Бишкек", ["Tashkent"] = "Ташкент",
        ["Tbilisi"] = "Тбилиси", ["Batumi"] = "Батуми", ["Yerevan"] = "Ереван", ["Baku"] = "Баку",
        ["Sharm el-Sheikh"] = "Шарм-эш-Шейх", ["Hurghada"] = "Хургада", ["Cairo"] = "Каир", ["Eilat"] = "Эйлат", ["Jerusalem"] = "Иерусалим",
        ["Tel Aviv"] = "Тель-Авив", ["Wādī Mūsá"] = "Вади-Муса", ["Petra"] = "Петра", ["Aqaba"] = "Акаба", ["Amman"] = "Амман",
        ["Istanbul"] = "Стамбул", ["Antalya"] = "Анталья", ["Alanya"] = "Аланья", ["Kemer"] = "Кемер", ["Side"] = "Сиде",
        ["Dubai"] = "Дубай", ["Abu Dhabi"] = "Абу-Даби", ["Bangkok"] = "Бангкок", ["Pattaya"] = "Паттайя", ["Phuket"] = "Пхукет",
        ["Rome"] = "Рим", ["Venice"] = "Венеция", ["Florence"] = "Флоренция", ["Milan"] = "Милан", ["Naples"] = "Неаполь",
        ["Paris"] = "Париж", ["Nice"] = "Ницца", ["Barcelona"] = "Барселона", ["Madrid"] = "Мадрид", ["Prague"] = "Прага",
        ["Vienna"] = "Вена", ["Berlin"] = "Берлин", ["Munich"] = "Мюнхен", ["Warsaw"] = "Варшава", ["Budapest"] = "Будапешт",
        ["London"] = "Лондон", ["Amsterdam"] = "Амстердам", ["Athens"] = "Афины", ["Helsinki"] = "Хельсинки", ["Riga"] = "Рига",
        ["Tallinn"] = "Таллин", ["Vilnius"] = "Вильнюс", ["Beijing"] = "Пекин", ["New York City"] = "Нью-Йорк",
    };

    private static readonly Dictionary<string, string> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Russia"] = "Россия", ["Belarus"] = "Беларусь", ["Ukraine"] = "Украина", ["Kazakhstan"] = "Казахстан", ["Kyrgyzstan"] = "Киргизия",
        ["Uzbekistan"] = "Узбекистан", ["Tajikistan"] = "Таджикистан", ["Turkmenistan"] = "Туркмения", ["Azerbaijan"] = "Азербайджан",
        ["Armenia"] = "Армения", ["Georgia"] = "Грузия", ["Moldova"] = "Молдова", ["Abkhazia"] = "Абхазия", ["Latvia"] = "Латвия",
        ["Lithuania"] = "Литва", ["Estonia"] = "Эстония", ["Finland"] = "Финляндия", ["Turkey"] = "Турция", ["Türkiye"] = "Турция",
        ["Egypt"] = "Египет", ["Israel"] = "Израиль", ["Jordan"] = "Иордания", ["United Arab Emirates"] = "ОАЭ", ["Thailand"] = "Таиланд",
        ["Vietnam"] = "Вьетнам", ["China"] = "Китай", ["India"] = "Индия", ["Sri Lanka"] = "Шри-Ланка", ["Maldives"] = "Мальдивы",
        ["Indonesia"] = "Индонезия", ["Japan"] = "Япония", ["South Korea"] = "Южная Корея", ["Mongolia"] = "Монголия",
        ["Italy"] = "Италия", ["France"] = "Франция", ["Spain"] = "Испания", ["Portugal"] = "Португалия", ["Germany"] = "Германия",
        ["Austria"] = "Австрия", ["Switzerland"] = "Швейцария", ["Czechia"] = "Чехия", ["Czech Republic"] = "Чехия", ["Poland"] = "Польша",
        ["Hungary"] = "Венгрия", ["Slovakia"] = "Словакия", ["Slovenia"] = "Словения", ["Croatia"] = "Хорватия", ["Serbia"] = "Сербия",
        ["Montenegro"] = "Черногория", ["Bulgaria"] = "Болгария", ["Romania"] = "Румыния", ["Greece"] = "Греция", ["Cyprus"] = "Кипр",
        ["Netherlands"] = "Нидерланды", ["The Netherlands"] = "Нидерланды", ["Belgium"] = "Бельгия", ["United Kingdom"] = "Великобритания",
        ["Ireland"] = "Ирландия", ["Norway"] = "Норвегия", ["Sweden"] = "Швеция", ["Denmark"] = "Дания", ["Iceland"] = "Исландия",
        ["Malta"] = "Мальта", ["Tunisia"] = "Тунис", ["Morocco"] = "Марокко", ["United States"] = "США", ["Canada"] = "Канада",
        ["Mexico"] = "Мексика", ["Cuba"] = "Куба", ["Dominican Republic"] = "Доминикана", ["Brazil"] = "Бразилия", ["Argentina"] = "Аргентина",
        ["Australia"] = "Австралия", ["Qatar"] = "Катар", ["Oman"] = "Оман", ["Saudi Arabia"] = "Саудовская Аравия", ["Iran"] = "Иран",
        ["Seychelles"] = "Сейшелы", ["Mauritius"] = "Маврикий", ["Tanzania"] = "Танзания", ["Kenya"] = "Кения",
    };
}
