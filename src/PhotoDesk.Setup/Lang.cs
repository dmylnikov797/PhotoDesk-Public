using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace PhotoDesk.Core;

internal static class Lang
{
    private static readonly Dictionary<string,string> English = Load();
    private static Dictionary<string,string> Load()
    {
        using var reader = new StreamReader(typeof(Lang).Assembly.GetManifestResourceStream("Strings.json"));
        return new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(reader.ReadToEnd());
    }
    public static string T(string key) => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? key : English[key];
    public static string F(string key, params object[] args) => string.Format(T(key), args);
}
