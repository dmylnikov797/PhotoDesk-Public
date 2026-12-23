using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace PhotoDesk.Core;

/// <summary>
/// The interface language. The Russian text itself is the key: <c>T("Подобрать фото")</c> gives the English text from
/// Strings.en.json when the app runs in English, and the Russian text as it is otherwise (or when a line is not
/// translated yet). Formats keep their holes as {0}, {1}: <c>F("Загружено: {0}.", n)</c>.
/// </summary>
public static class Lang
{
    /// <summary>The setting's values: follow Windows / Android, or one language whatever the system's is.</summary>
    public const string System = "system", Russian = "ru", English = "en";

    private static readonly CultureInfo RussianCulture = new("ru-RU");
    private static readonly CultureInfo EnglishCulture = new("en-US");
    private static readonly Lazy<Dictionary<string, string>> EnglishText = new(LoadEnglish);

    /// <summary>True for Russian (English is the default until <see cref="Set"/> runs).</summary>
    public static bool IsRussian { get; private set; }

    /// <summary>"ru" or "en": interface language code.</summary>
    public static string Code => IsRussian ? Russian : English;

    /// <summary>Dates, month names and numbers in the interface language.</summary>
    public static CultureInfo Culture => IsRussian ? RussianCulture : EnglishCulture;

    /// <summary>
    /// Chooses the language once at start: "ru" or "en" as set by the user; otherwise Russian on a Russian system and
    /// English on any other.
    /// </summary>
    public static void Set(string? preference)
    {
        IsRussian = preference switch
        {
            Russian => true,
            English => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru",
        };
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = Culture;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Culture;
    }

    /// <summary>The text in the interface language.</summary>
    public static string T(string russian) =>
        IsRussian || !EnglishText.Value.TryGetValue(russian, out var english) ? russian : english;

    /// <summary>A format in the interface language, filled in: <c>F("Выбрано: {0}", n)</c>.</summary>
    public static string F(string russian, params object?[] args) => string.Format(Culture, T(russian), args);

    /// <summary>One of two texts, for whole sentences that differ too much to share a format.</summary>
    public static string Pick(string russian, string english) => IsRussian ? russian : english;

    private static Dictionary<string, string> LoadEnglish()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PhotoDesk.Core.Strings.en.json");
        if (stream is null)
            return [];
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }
}
