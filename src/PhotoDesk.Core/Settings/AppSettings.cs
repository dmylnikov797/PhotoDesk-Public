namespace PhotoDesk.Core.Settings;

public sealed class AppSettings
{
    public string LocalUrl { get; set; } = "";
    public string ExternalUrl { get; set; } = "";
    public string Email { get; set; } = "";

    /// <summary>Session token from password login, encrypted with DPAPI for the current Windows user (base64).</summary>
    public string? ProtectedAccessToken { get; set; }

    /// <summary>Legacy API key (before password login), DPAPI-encrypted. Works for browsing but not for sync.</summary>
    public string? ProtectedApiKey { get; set; }

    /// <summary>Last signed-in user, so their offline library can be opened without the server.</summary>
    public string? LastUserId { get; set; }

    public int PreviewCacheLimitMb { get; set; } = 2048;
    public bool PrefetchThumbnails { get; set; } = true;

    public List<Library.SavedSearch> SavedSearches { get; set; } = [];

    /// <summary>Culling: jump to the next photo after a rating / reject.</summary>
    public bool CullAutoAdvance { get; set; } = true;

    /// <summary>Photos put into the "Не показывать" folder of the "on this day" desk (asset ids).</summary>
    public List<string> DeskHidden { get; set; } = [];

    /// <summary>"system", "light" or "dark".</summary>
    public string Language { get; set; } = "en";
    public string Theme { get; set; } = "system";

    /// <summary>Where the window was when PhotoDesk was last closed; null before the first close.</summary>
    public WindowPlacement? Window { get; set; }

}

/// <summary>The window's normal (not maximized) bounds in screen pixels, and whether it was maximized.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized);
