using System.Globalization;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// A photo of the grid. A thumbnail already on the phone is handed over at once (a file path — Android's image loader
/// decodes it, keeps it in its memory cache and frees it as it likes); one not yet downloaded is fetched when the grid
/// first shows it, and the tile is updated when it arrives.
/// </summary>
public sealed class GridPhoto(LibraryAsset asset, MediaKind kind = MediaKind.Thumbnail) : Item
{
    private bool _requested;
    private bool _loading = true;

    public LibraryAsset Asset { get; } = asset;
    public string Id => Asset.Id;
    public bool IsVideo => Asset.IsVideo;
    public bool IsFavorite => Asset.IsFavorite;

    /// <summary>True until the picture has arrived (the viewer shows a wheel meanwhile).</summary>
    public bool IsLoading
    {
        get => _loading;
        private set
        {
            _loading = value;
            Changed();
        }
    }

    public ImageSource? Image
    {
        get
        {
            if (_requested)
                return Picture;
            _requested = true;
            if (Phone.Media.CachedPath(Asset.Id, kind) is { } cached)
            {
                // From the phone's cache: no waiting, no extra round through the UI thread.
                Picture = ImageSource.FromFile(cached);
                _loading = false;
                return Picture;
            }
            _ = LoadAsync();
            return null;
        }
    }

    private async Task LoadAsync()
    {
        var path = await Phone.Media.GetFileAsync(Asset.Id, kind);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (path is not null)
            {
                Picture = ImageSource.FromFile(path);
                Changed(nameof(Image));
            }
            IsLoading = false;
        });
    }
}

/// <summary>
/// All photos, newest first, month by month — from the library saved on the phone. The grid itself is Android's own
/// (<see cref="PhotoGrid"/>): smooth scrolling over tens of thousands of photos, thumbnails cached in memory and on
/// disk. Pull down to sync; selecting and the rest are <see cref="AssetsPage"/>'s.
/// </summary>
public sealed class PhotosPage : AssetsPage
{
    private RefreshView? _refresh;
    private readonly Highlights _highlights;

    public PhotosPage() : base(T("Фото"), db => Task.Run(() => db.QueryTimeline(TimelineQuery.AllPhotos)),
        "photos", T("Фото пока нет"), T("Снимки с телефона можно загружать в Immich — включите это в настройках (кружок справа вверху)."))
    {
        AppHeader.Attach(this, T("Фото"));
        _highlights = new Highlights(this);
        Tiles.Header = _highlights;
        // A sync in the background does not rebuild the grid under the finger: new photos come with the next pull.
        this.WhileLoaded(h => Phone.LibraryChanged += h, h => Phone.LibraryChanged -= h, async () =>
        {
            if (Assets.Count == 0)
                await LoadAsync();
            else
            {
                MarkStale();
                Summary.Text = F("{0} · есть новые фото — потяните вниз", Core.Ru.Photos(Assets.Count));
            }
        });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _highlights.LoadAsync();
    }

    protected override View Wrap(View grid)
    {
        _refresh = new RefreshView { Content = grid };
        _refresh.Command = new Command(async () =>
        {
            if (await Phone.SyncAsync() is { } error)
                Snack.Show(error);
            await LoadAsync();
            await _highlights.LoadAsync(force: true);
            _refresh.IsRefreshing = false;
        });
        return _refresh;
    }
}
