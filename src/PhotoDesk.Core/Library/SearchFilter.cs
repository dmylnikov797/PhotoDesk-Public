namespace PhotoDesk.Core.Library;

/// <summary>
/// Search criteria. Metadata criteria are answered by the local library (works offline);
/// <see cref="Text"/> is a "smart" (CLIP) search that only the server can run.
/// </summary>
public sealed record SearchFilter
{
    public string? Text { get; init; }
    /// <summary>All of these people must be in the photo.</summary>
    public IReadOnlyList<string> PersonIds { get; init; } = [];
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public string? Country { get; init; }
    public string? City { get; init; }
    public string? Make { get; init; }
    public string? Model { get; init; }
    /// <summary>null = photos and videos.</summary>
    public bool? IsVideo { get; init; }
    public bool FavoritesOnly { get; init; }
    public int? MinRating { get; init; }
    /// <summary>Only photos marked "rejected" (Immich rating -1), e.g. kept after culling.</summary>
    public bool RejectedOnly { get; init; }
    public bool NotInAlbum { get; init; }
    public string? AlbumId { get; init; }

    public bool HasMetadataCriteria =>
        PersonIds.Count > 0 || From is not null || To is not null || Country is not null || City is not null
        || Make is not null || Model is not null || IsVideo is not null || FavoritesOnly || MinRating is not null
        || RejectedOnly || NotInAlbum || AlbumId is not null;

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && !HasMetadataCriteria;
}

/// <summary>A search the user saved under a name (shown in the sidebar).</summary>
public sealed record SavedSearch(string Name, SearchFilter Filter);

public sealed record PersonSummary(string Id, string Name, int PhotoCount, DateOnly? BirthDate = null);

public sealed record PlaceSummary(string? Country, string City, int PhotoCount, string CoverAssetId);

public sealed record MapPoint(string Id, double Lat, double Lon);

public enum SuggestionKind
{
    Person,
    Place,
    Album,
}

public sealed record Suggestion(SuggestionKind Kind, string Id, string Title, string? Detail);
