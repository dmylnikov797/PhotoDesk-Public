namespace PhotoDesk.Core.Immich;

// DTOs mirror the Immich v3.3.1 OpenAPI spec; only the fields the app uses are declared.

public sealed class ServerPingDto
{
    public string? Res { get; set; }
}

public sealed class ServerVersionDto
{
    public int Major { get; set; }
    public int Minor { get; set; }
    public int Patch { get; set; }

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

public sealed class LoginResponseDto
{
    public string AccessToken { get; set; } = "";
    public string UserId { get; set; } = "";
    public string UserEmail { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class UserDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
}

public sealed class TimeBucketDto
{
    /// <summary>Start of the bucket, "YYYY-MM-DD" (one bucket per month).</summary>
    public string TimeBucket { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>Columnar response: element i of every array describes asset i.</summary>
public sealed class TimeBucketAssetsDto
{
    public List<string> Id { get; set; } = [];
    public List<bool> IsImage { get; set; } = [];
    public List<bool> IsFavorite { get; set; } = [];
    public List<string> FileCreatedAt { get; set; } = [];
    public List<double?> LocalOffsetHours { get; set; } = [];
    public List<double?> Ratio { get; set; } = [];
    public List<string?> Thumbhash { get; set; } = [];
}

public sealed class AssetDto
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public bool IsFavorite { get; set; }
    public DateTime? LocalDateTime { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string? Thumbhash { get; set; }

    public bool IsVideo => string.Equals(Type, "VIDEO", StringComparison.OrdinalIgnoreCase);
}

public sealed class SearchAssetsDto
{
    public List<AssetDto> Items { get; set; } = [];
    public string? NextPage { get; set; }
}

public sealed class SearchResponseDto
{
    public SearchAssetsDto Assets { get; set; } = new();
}

public sealed class MemoryDataDto
{
    public int? Year { get; set; }
}

public sealed class MemoryDto
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public DateTime? MemoryAt { get; set; }
    public MemoryDataDto? Data { get; set; }
    public List<AssetDto> Assets { get; set; } = [];
}

public sealed class PersonDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateOnly? BirthDate { get; set; }
    public bool IsHidden { get; set; }
}

public sealed class PeoplePageDto
{
    public List<PersonDto> People { get; set; } = [];
    public bool HasNextPage { get; set; }
}

/// <summary>A comment (or like) in an album's activity feed; Immich ties comments to an album.</summary>
public sealed class ActivityDto
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Comment { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? AssetId { get; set; }
    public UserDto? User { get; set; }
}

public sealed class ExifDto
{
    public DateTime? DateTimeOriginal { get; set; }
    public string? TimeZone { get; set; }
    public string? Make { get; set; }
    public string? Model { get; set; }
    public string? LensModel { get; set; }
    public double? FNumber { get; set; }
    public string? ExposureTime { get; set; }
    public double? FocalLength { get; set; }
    public int? Iso { get; set; }
    public int? ExifImageWidth { get; set; }
    public int? ExifImageHeight { get; set; }
    public long? FileSizeInByte { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Country { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Description { get; set; }
    public int? Rating { get; set; }
    public string? Orientation { get; set; }
}

public sealed class TagDto
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
}

/// <summary>Full asset details (GET /assets/{id}) for the viewer's info panel.</summary>
public sealed class AssetDetailDto
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public DateTime? LocalDateTime { get; set; }
    public bool IsFavorite { get; set; }
    public string? Visibility { get; set; }
    public bool IsTrashed { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public ExifDto? ExifInfo { get; set; }
    public List<PersonDto> People { get; set; } = [];
    public List<TagDto> Tags { get; set; } = [];
    /// <summary>The short video of a Live Photo (iPhone / Android motion photo).</summary>
    public string? LivePhotoVideoId { get; set; }
    /// <summary>Video length in milliseconds (Immich 3.x); null for photos.</summary>
    public long? Duration { get; set; }
}

public sealed class BulkIdResultDto
{
    public string Id { get; set; } = "";
    public bool Success { get; set; }
    public string? Error { get; set; }
}

public sealed class AlbumDto
{
    public string Id { get; set; } = "";
    public string AlbumName { get; set; } = "";
    public string? AlbumThumbnailAssetId { get; set; }
    public int AssetCount { get; set; }
    public bool Shared { get; set; }
    public DateTime? LastModifiedAssetTimestamp { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>Which slice of the library a timeline shows (all photos, favorites, an album, …).</summary>
public sealed record TimelineQuery(
    string? PersonId = null,
    string? AlbumId = null,
    bool? IsFavorite = null,
    bool IsTrashed = false,
    string? Visibility = "timeline")
{
    public static TimelineQuery AllPhotos { get; } = new();
    public static TimelineQuery Favorites { get; } = new(IsFavorite: true, Visibility: null);
    public static TimelineQuery Archive { get; } = new(Visibility: "archive");
    public static TimelineQuery Trash { get; } = new(IsTrashed: true, Visibility: null);

    public static TimelineQuery ForPerson(string personId) => new(PersonId: personId);
    public static TimelineQuery ForAlbum(string albumId) => new(AlbumId: albumId, Visibility: null);

    internal string ToQueryString()
    {
        var parts = new List<string> { "withStacked=true" };
        if (Visibility is not null) parts.Add("visibility=" + Visibility);
        if (PersonId is not null) parts.Add("personId=" + PersonId);
        if (AlbumId is not null) parts.Add("albumId=" + AlbumId);
        if (IsFavorite is not null) parts.Add("isFavorite=" + (IsFavorite.Value ? "true" : "false"));
        if (IsTrashed) parts.Add("isTrashed=true");
        return "?" + string.Join('&', parts);
    }
}

public enum MediaKind
{
    Thumbnail,
    Preview,
    PersonFace,
    /// <summary>Preview without crop/rotate edits (for the crop editor); not cached.</summary>
    PreviewUnedited,
}
