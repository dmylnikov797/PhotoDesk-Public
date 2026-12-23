using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhotoDesk.Core.Immich;

namespace PhotoDesk.Core.Settings;

/// <summary>Persists settings in %LOCALAPPDATA%\PhotoDesk\settings.json.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The demo mode keeps everything in its own folder, away from the real library and settings.</summary>
    /// <remarks>PHOTODESK_PUBLIC_DATA overrides the folder, so a first run can be tried without touching the real library.</remarks>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("PHOTODESK_PUBLIC_DATA") is { Length: > 0 } custom ? custom
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Demo.DemoMode.IsOn ? "PhotoDeskPublic-Demo" : "PhotoDeskPublic");

    private static string FilePath => Path.Combine(DataDir, "settings.json");

    public AppSettings Current { get; private set; } = new();

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch (JsonException)
        {
            Current = new();
        }
        return Current;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Json));
    }

    public ImmichCredentials GetCredentials() =>
        new(Unprotect(Current.ProtectedAccessToken), Unprotect(Current.ProtectedApiKey));

    public void SetAccessToken(string? token) => Current.ProtectedAccessToken = token is null ? null : Protect(token);


    private static string Protect(string value) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
