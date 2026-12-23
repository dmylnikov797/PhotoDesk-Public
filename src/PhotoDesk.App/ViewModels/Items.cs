using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PhotoDesk.Core.Immich;
using PhotoDesk.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.ViewModels;

/// <summary>One photo/video tile. The thumbnail is loaded only while the tile is on screen.</summary>
public sealed partial class PhotoItem(string id, bool isVideo, bool isFavorite, double ratio, string? thumbhash = null) : ObservableObject
{
    private bool _wanted;
    private bool _loading;

    public string Id { get; } = id;
    internal string LocalDateTime { get; set; } = "";
    public bool IsVideo { get; } = isVideo;
    public double Ratio { get; } = ratio;
    public string? Thumbhash { get; } = thumbhash;
    public Visibility VideoVisibility { get; } = isVideo ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private ImageSource? _thumbnail;

    /// <summary>Blurred preview decoded from the thumbhash, shown until the real thumbnail arrives.</summary>
    [ObservableProperty]
    private ImageSource? _placeholder;

    [ObservableProperty]
    private bool _isFavorite = isFavorite;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>1–5 stars, -1 rejected, null unrated.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingText), nameof(RatingVisibility))]
    private int? _rating = Ratings.Get(id);

    public string RatingText => Rating is > 0 ? $"★{Rating}" : "";

    public Visibility RatingVisibility => Rating is > 0 ? Visibility.Visible : Visibility.Collapsed;

    public async void Load()
    {
        _wanted = true;
        if (Thumbnail is not null || _loading)
            return;

        Placeholder ??= ImageLoader.FromThumbHash(Thumbhash);
        _loading = true;
        try
        {
            var bytes = await AppServices.Media.GetAsync(Id, MediaKind.Thumbnail);
            if (!_wanted)
                return;
            var image = await ImageLoader.FromBytesAsync(bytes);
            if (image is null && bytes is { Length: > 0 })
            {
                // A cached file that does not open (cut short, an error page saved as a picture): fetched again once.
                bytes = await AppServices.Media.RefreshAsync(Id, MediaKind.Thumbnail);
                if (!_wanted)
                    return;
                image = await ImageLoader.FromBytesAsync(bytes);
            }
            if (_wanted)
                Thumbnail = image;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Frees the decoded bitmap when the tile scrolls away (it stays in the disk cache).</summary>
    public void Unload()
    {
        _wanted = false;
        Thumbnail = null;
        Placeholder = null;
    }
}

/// <summary>One month of the timeline.</summary>
public sealed class PhotoGroup(string title, IEnumerable<PhotoItem> items) : List<PhotoItem>(items)
{
    public string Title { get; } = title;
    public DateTime Month { get; init; }
}

// Rows of the justified timeline: a month header followed by rows of tiles.
public abstract class TimelineRow;

/// <summary>A month header; with a <paramref name="group"/> it has a circle that selects the whole month.</summary>
public sealed class HeaderRow(string title, string subtitle, PhotoGroup? group = null) : TimelineRow, System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;

    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public PhotoGroup? Group { get; } = group;
    public Visibility CheckVisibility => Group is null ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>Every photo of the month is selected.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new(nameof(IsSelected)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

public sealed class PhotoRow(IReadOnlyList<PhotoTile> tiles, double height) : TimelineRow
{
    public IReadOnlyList<PhotoTile> Tiles { get; } = tiles;
    public double Height { get; } = height;
}

public sealed class PhotoTile(PhotoItem item, double width, double height)
{
    public PhotoItem Item { get; } = item;
    public double Width { get; } = width;
    public double Height { get; } = height;
}

public sealed class TimelineRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? HeaderTemplate { get; set; }
    public DataTemplate? RowTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is HeaderRow ? HeaderTemplate : RowTemplate;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>"On this day" card: a cover picture and every asset of that year.</summary>
public sealed partial class MemoryCard(int year, string title, string subtitle, IReadOnlyList<string> assetIds) : ObservableObject
{
    public int Year { get; } = year;
    public string Title { get; } = title;
    public string Subtitle { get; } = subtitle;
    public IReadOnlyList<string> AssetIds { get; } = assetIds;

    [ObservableProperty]
    private ImageSource? _cover;

    public async void Load()
    {
        var bytes = await AppServices.Media.GetAsync(AssetIds[0], MediaKind.Preview);
        Cover = await ImageLoader.FromBytesAsync(bytes, 480);
    }
}

public sealed partial class AlbumItem(AlbumDto album) : ObservableObject
{
    public AlbumDto Album { get; } = album;
    public string Name => Album.AlbumName;
    public string Subtitle => Core.Ru.Photos(Album.AssetCount) + (Album.Shared ? T(" · общий") : "");

    [ObservableProperty]
    private ImageSource? _cover;

    public async void Load()
    {
        if (Album.AlbumThumbnailAssetId is not { } id)
            return;
        var bytes = await AppServices.Media.GetAsync(id, MediaKind.Thumbnail);
        Cover = await ImageLoader.FromBytesAsync(bytes, 400);
    }
}

public sealed partial class BirthdayItem(string personId, string name, string subtitle, bool isToday) : ObservableObject
{
    public string PersonId { get; } = personId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BirthText))]
    private string _name = name;

    public string Subtitle { get; } = subtitle;
    public Visibility TodayVisibility { get; } = isToday ? Visibility.Visible : Visibility.Collapsed;

    [ObservableProperty]
    private ImageSource? _photo;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BirthText))]
    private DateOnly? _birthDate;

    /// <summary>"🎂 12 мар. 1980", or an invitation to set the date.</summary>
    public string BirthText => BirthDate is { } d
        ? "🎂 " + d.ToString("d MMM yyyy", PhotoDesk.Core.Lang.Culture)
        : Name.Length == 0 ? T("+ имя и дата") : T("+ дата рождения");

    public async void Load()
    {
        var bytes = await AppServices.Media.GetAsync(PersonId, MediaKind.PersonFace);
        Photo = await ImageLoader.FromBytesAsync(bytes, 96);
    }
}

/// <summary>Navigation parameter that says which menu item should be highlighted.</summary>
public interface INavTarget
{
    string NavTag { get; }
}

public sealed record TimelineArgs(string Title, TimelineQuery Query, string NavTag, string? EmptyText = null) : INavTarget
{
    public static TimelineArgs AllPhotos { get; } = new(T("Фото"), TimelineQuery.AllPhotos, "photos");
    public static TimelineArgs Favorites { get; } = new(T("Избранное"), TimelineQuery.Favorites, "favorites",
        T("Отмечайте фото сердечком — они соберутся здесь."));
    public static TimelineArgs Archive { get; } = new(T("Архив"), TimelineQuery.Archive, "archive",
        T("В архиве ничего нет. Архивные фото не показываются в общей ленте."));
    public static TimelineArgs Trash { get; } = new(T("Корзина"), TimelineQuery.Trash, "trash", T("Корзина пуста."));

    public static TimelineArgs ForAlbum(AlbumDto a) => new(a.AlbumName, TimelineQuery.ForAlbum(a.Id), "album:" + a.Id, T("В альбоме нет фото."));
    public static TimelineArgs ForPerson(string id, string name) => new(name, TimelineQuery.ForPerson(id), "photos");
}

/// <summary>Opens the search page with a filter applied; <paramref name="SavedName"/> when it is a saved search.</summary>
public sealed record SearchArgs(Core.Library.SearchFilter Filter, string? SavedName = null) : INavTarget
{
    public string NavTag => SavedName is null ? "search" : "saved:" + SavedName;
}

public sealed partial class PlaceItem(Core.Library.PlaceSummary place) : ObservableObject
{
    public Core.Library.PlaceSummary Place { get; } = place;
    public string City => Place.City;
    public string Subtitle => $"{Place.Country} · {Core.Ru.Photos(Place.PhotoCount)}";

    [ObservableProperty]
    private ImageSource? _cover;

    public async void Load()
    {
        var bytes = await AppServices.Media.GetAsync(Place.CoverAssetId, MediaKind.Thumbnail);
        Cover = await ImageLoader.FromBytesAsync(bytes, 320);
    }
}

/// <summary>Opens culling for these photos (in this order).</summary>
public sealed record CullArgs(IReadOnlyList<string> Ids, string Title);

/// <summary>
/// One frame in the culling filmstrip.
/// Everything involving nullable value types (constructor, rating, date) is internal: the WinAppSDK 1.6
/// XAML compiler crashes silently when a type used in OneWay x:Bind has such public members.
/// </summary>
public sealed partial class CullItem : ObservableObject
{
    private readonly DateTime? _taken;
    private int? _rating;

    internal CullItem(Core.Library.LibraryAsset asset, int? rating)
    {
        Id = asset.Id;
        _taken = Core.Library.LibraryDb.ParseDatePublic(asset.LocalDateTime);
        _rating = rating;
        _isFavorite = asset.IsFavorite;
    }

    public string Id { get; }

    internal DateTime? GetTaken() => _taken;

    /// <summary>1–5 stars, -1 = rejected, null = unrated.</summary>
    internal int? GetRating() => _rating;

    internal void SetRating(int? value)
    {
        if (_rating == value)
            return;
        _rating = value;
        OnPropertyChanged(nameof(StarsText));
        OnPropertyChanged(nameof(RejectedVisibility));
        OnPropertyChanged(nameof(ReviewedOpacity));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FavoriteVisibility), nameof(ReviewedOpacity))]
    private bool _isFavorite;

    /// <summary>Touched in this session (any decision), even if the decision was then undone to "unrated".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReviewedOpacity))]
    private bool _touched;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentBorder))]
    private bool _isCurrent;

    [ObservableProperty]
    private ImageSource? _thumbnail;

    public bool IsRejected => _rating == Core.Library.LibraryOp.Rejected;
    public bool IsReviewed => _rating is not null || Touched;
    public bool IsRated => _rating is > 0;
    public string StarsText => _rating is int r and > 0 ? new string('★', r) : "";
    public Visibility RejectedVisibility => IsRejected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FavoriteVisibility => IsFavorite ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>Reviewed frames are dimmed in the filmstrip so the remaining ones stand out.</summary>
    public double ReviewedOpacity => IsReviewed ? 0.55 : 1;
    public Thickness CurrentBorder => new(IsCurrent ? 3 : 0);

    public async void Load()
    {
        if (Thumbnail is not null)
            return;
        Thumbnail = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(Id, MediaKind.Thumbnail), 200);
    }
}

public sealed record PlaceholderArgs(string NavTag, string Glyph, string Title, string Text) : INavTarget;

public sealed partial class MemoryThumbnail(string id, int? year) : ObservableObject
{
    public PhotoItem Photo { get; } = new(id, false, false, 1);
    public string YearLabel { get; } = year?.ToString() ?? "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Width), nameof(Height))]
    private bool _isCurrent;

    public double Width => IsCurrent ? 57.5 : 50;
    public double Height => IsCurrent ? 62.1 : 54;
}

public sealed record ViewerArgs(IReadOnlyList<string> Ids, int Index, IReadOnlyDictionary<string, int>? MemoryYears = null)
{
    public static ViewerArgs ForMemories(IEnumerable<(int Year, IReadOnlyList<string> Ids)> years, string startId)
    {
        var ids = new List<string>();
        var yearById = new Dictionary<string, int>();
        foreach (var (year, photos) in years)
            foreach (var id in photos)
                if (yearById.TryAdd(id, year))
                    ids.Add(id);
        return new ViewerArgs(ids, Math.Max(0, ids.IndexOf(startId)), yearById);
    }
}

/// <summary>
/// The "on this day" desk: the photos of each past year and the year whose card was clicked (another number: all years).
/// <paramref name="ShowPicture"/> (demo screenshots) chooses a photo of each year and opens the picture straight away.
/// </summary>
public sealed record DeskArgs(IReadOnlyList<(int Year, IReadOnlyList<string> Ids)> Years, int Year, bool ShowPicture = false);
