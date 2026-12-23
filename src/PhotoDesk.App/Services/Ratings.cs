namespace PhotoDesk.Services;

/// <summary>
/// Star ratings of the whole library (1–5, -1 = rejected), kept in memory for the stars on the photo tiles and the
/// rating filter. Read again from the local library after every change there; a rating set in the app is applied here at once.
/// </summary>
public static class Ratings
{
    private static Dictionary<string, int> s_all = [];
    private static int s_version;

    /// <summary>Raised on the UI thread after ratings were read or set.</summary>
    public static event Action? Changed;

    public static void Start() => AppServices.Library.LibraryChanged += () => _ = ReloadAsync();

    /// <summary>1–5, -1 (rejected) or null (unrated).</summary>
    public static int? Get(string id) => s_all.TryGetValue(id, out var rating) ? rating : null;

    public static async Task ReloadAsync()
    {
        var version = ++s_version;
        Dictionary<string, int> all;
        try
        {
            all = await AppServices.Library.GetAllRatingsAsync();
        }
        catch (Exception)
        {
            return;
        }
        if (version != s_version)
            return;
        s_all = all;
        Changed?.Invoke();
    }

    public static void Set(IEnumerable<string> ids, int? rating)
    {
        ++s_version; // a reading still under way may carry the old value
        foreach (var id in ids)
        {
            if (rating is null)
                s_all.Remove(id);
            else
                s_all[id] = rating.Value;
        }
        Changed?.Invoke();
    }

    /// <summary>"★★★★☆" for 4.</summary>
    public static string Stars(int rating) => new string('★', Math.Clamp(rating, 0, 5)) + new string('☆', 5 - Math.Clamp(rating, 0, 5));
}
