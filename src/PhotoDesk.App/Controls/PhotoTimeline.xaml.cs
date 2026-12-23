using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using CoreVirtualKeyStates = Windows.UI.Core.CoreVirtualKeyStates;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Controls;

public sealed record TimelineState(bool IsLoading, int Total, string? Error);

/// <summary>
/// Virtualized justified photo timeline grouped by month, with multi-select actions and a year scrubber.
/// <see cref="Header"/> scrolls together with the photos, so pages can put titles or widgets above the grid.
/// </summary>
public sealed partial class PhotoTimeline : UserControl
{
    public const string OpenAnimationKey = "PhotoOpen";

    private const int ParallelBuckets = 4;
    private const double Spacing = 4;
    private const double MinRowHeight = 120;
    private const double MaxRowHeight = 420;
    private const double RowHeightStep = 30;
    // Height of a month header row as laid out by HeaderRowTemplate (margins + text); used for scrubber math only.
    private const double HeaderRowHeight = 67;

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;
    private static double s_rowHeight = 220;

    private readonly List<PhotoGroup> _groups = [];
    private readonly List<PhotoItem> _all = [];
    private readonly Dictionary<PhotoItem, int> _index = [];
    private readonly HashSet<PhotoItem> _selected = [];
    private readonly List<Section> _sections = [];
    private readonly DispatcherQueueTimer _relayoutTimer;
    private readonly DispatcherQueueTimer _scrubberTimer;
    private readonly DispatcherQueueTimer _toastTimer;
    private readonly DispatcherQueueTimer _libraryReloadTimer;
    private bool _fromLibrary;
    private int _libraryLoadVersion;
    private ObservableCollection<TimelineRow> _rows = [];
    private bool _rowsNeedLayout;
    private double _layoutWidth;
    private double _layoutRowHeight;
    private double _totalHeight;
    private int _anchor = -1;
    private bool _scrubbing;
    private CancellationTokenSource? _loadCts;
    private ImmichClient? _loadedFrom;
    private TimelineQuery? _loadedQuery;
    private ScrollViewer? _scroller;
    private IReadOnlyList<Core.Library.LibraryAsset> _source = [];   // the last list from the library, before the rating filter
    private string? _sourceTitle;
    private int? _minRating;

    /// <summary>Where a month starts: its header row index and its estimated vertical offset.</summary>
    private sealed record Section(PhotoGroup Group, int Year, int RowIndex, double Offset);

    public PhotoTimeline()
    {
        InitializeComponent();
        RowsList.ItemsSource = _rows;

        _relayoutTimer = CreateTimer(120, () => RebuildRows());
        _scrubberTimer = CreateTimer(200, RedrawScrubber);
        _toastTimer = CreateTimer(3500, () => Toast.IsOpen = false);
        // After a sync or a local change, re-read the library (debounced) keeping the scroll position.
        _libraryReloadTimer = CreateTimer(400, () => _ = ReloadFromLibraryAsync());
        AppServices.Library.LibraryChanged += () => _libraryReloadTimer.Start();

        // Ctrl + mouse wheel changes the tile size; handledEventsToo because the ScrollViewer marks wheel events handled.
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnPointerWheelChanged), true);

        // A photo was rotated/cropped: re-read its fresh thumbnail.
        EditService.AssetEdited += id =>
        {
            foreach (var item in _all.Where(i => i.Id == id))
            {
                item.Unload();
                item.Load();
            }
        };

        Ratings.Changed += () =>
        {
            foreach (var item in _all)
                item.Rating = Ratings.Get(item.Id);
        };

        AppServices.FavoritesChanged += (ids, isFavorite) =>
        {
            var changed = ids.ToHashSet();
            foreach (var item in _all.Where(i => changed.Contains(i.Id)))
                item.IsFavorite = isFavorite;
        };

        AddShortcut(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (_selected.Count == 0) return false;
            ClearSelection();
            return true;
        });
        AddShortcut(VirtualKey.A, VirtualKeyModifiers.Control, () =>
        {
            if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or AutoSuggestBox || _all.Count == 0) return false;
            SelectAll();
            return true;
        });
    }

    /// <summary>Month headers get a circle that selects the whole month (set before the photos are shown).</summary>
    public bool MonthSelection { get; set; }

    /// <summary>Raised after the selection changes.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Every photo shown is selected.</summary>
    public bool AllSelected => _all.Count > 0 && _selected.Count >= _all.Count && _all.All(i => i.IsSelected);

    public void SelectAll()
    {
        foreach (var item in _all)
            SetSelected(item, true);
        UpdateSelectionBar();
    }

    public void UnselectAll() => ClearSelection();

    private void HeaderCheck_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: HeaderRow { Group: { Count: > 0 } group } })
            return;
        var on = !group.All(i => i.IsSelected);
        foreach (var item in group)
            SetSelected(item, on);
        _anchor = -1;
        UpdateSelectionBar();
    }

    public object? Header
    {
        get => RowsList.Header;
        set => RowsList.Header = value;
    }

    public string EmptyText
    {
        get => EmptyTextBlock.Text;
        set => EmptyTextBlock.Text = value;
    }

    public event EventHandler<ViewerArgs>? PhotoInvoked;

    /// <summary>Only photos with at least this many stars (null: all). Works on the local library only.</summary>
    public int? MinRating
    {
        get => _minRating;
        set
        {
            if (_minRating == value)
                return;
            _minRating = value;
            if (_fromLibrary || _sourceTitle is not null || _source.Count > 0)
                Fill(_source, keepPosition: false, _sourceTitle);
        }
    }

    /// <summary>The rating filter can be used: the photos come from the local library.</summary>
    public bool CanFilterByRating => AppServices.Library.HasData;

    public event EventHandler<TimelineState>? StateChanged;

    public (int Count, int? FirstYear, int? LastYear) GetPhotoStatistics()
    {
        var count = 0;
        int? firstYear = null, lastYear = null;
        foreach (var group in _groups)
        {
            var photos = group.Count(item => !item.IsVideo);
            count += photos;
            if (photos == 0 || group.Month is not { Year: > 1 } month)
                continue;
            firstYear = Math.Min(firstYear ?? month.Year, month.Year);
            lastYear = Math.Max(lastYear ?? month.Year, month.Year);
        }
        return (count, firstYear, lastYear);
    }

    /// <summary>True when this query is already shown and up to date (e.g. back from the viewer).</summary>
    public bool IsShowing(TimelineQuery query) =>
        _loadedQuery == query && (_fromLibrary
            ? AppServices.Library.HasData
            : _loadedFrom is not null && _loadedFrom == AppServices.Connection.Client);

    /// <summary>Shows a slice of the library: from the local copy when synced, otherwise straight from the server.</summary>
    public async Task LoadAsync(TimelineQuery query)
    {
        if (AppServices.Library.HasData)
        {
            _loadCts?.Cancel();
            await LoadFromLibraryAsync(query, keepPosition: false);
            return;
        }

        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var ct = cts.Token;

        _groups.Clear();
        _all.Clear();
        _index.Clear();
        _selected.Clear();
        _sections.Clear();
        _totalHeight = 0;
        _rows = [];
        RowsList.ItemsSource = _rows;
        EmptyState.Visibility = Visibility.Collapsed;
        UpdateSelectionBar();

        var client = AppServices.Connection.Client;
        _loadedFrom = client;
        _loadedQuery = query;
        _fromLibrary = false;
        if (client is null)
        {
            StateChanged?.Invoke(this, new TimelineState(false, 0, T("Нет подключения к серверу. Проверьте настройки.")));
            return;
        }

        StateChanged?.Invoke(this, new TimelineState(true, 0, null));
        var total = 0;
        string? error = null;
        try
        {
            var buckets = await client.GetTimeBucketsAsync(query, ct);
            total = buckets.Sum(b => b.Count);
            StateChanged?.Invoke(this, new TimelineState(true, total, null));
            EmptyState.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;

            // Fetch several months in parallel but add them to the grid in timeline order.
            using var gate = new SemaphoreSlim(ParallelBuckets);
            var pending = buckets.Select(async b =>
            {
                await gate.WaitAsync(ct);
                try { return await client.GetTimeBucketAsync(b.TimeBucket, query, ct); }
                finally { gate.Release(); }
            }).ToList();

            for (var i = 0; i < buckets.Count; i++)
            {
                var assets = await pending[i];
                if (ct.IsCancellationRequested)
                    return;
                AddGroup(buckets[i], assets);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            error = T("Не удалось загрузить фото: ") + ex.Message;
        }

        if (_loadCts == cts)
            StateChanged?.Invoke(this, new TimelineState(false, total, error));
    }

    private void AddGroup(TimeBucketDto bucket, TimeBucketAssetsDto assets)
    {
        var items = new List<PhotoItem>(assets.Id.Count);
        for (var i = 0; i < assets.Id.Count; i++)
        {
            var ratio = JustifiedLayout.ClampRatio(i < assets.Ratio.Count ? assets.Ratio[i] : null);
            var item = new PhotoItem(assets.Id[i], !At(assets.IsImage, i, true), At(assets.IsFavorite, i, false), ratio,
                i < assets.Thumbhash.Count ? assets.Thumbhash[i] : null)
            {
                LocalDateTime = i < assets.FileCreatedAt.Count ? assets.FileCreatedAt[i] : "",
            };
            _index[item] = _all.Count;
            _all.Add(item);
            items.Add(item);
        }

        var month = DateTime.ParseExact(bucket.TimeBucket[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var group = new PhotoGroup(MonthTitle(month), items) { Month = month };
        _groups.Add(group);

        // Before the first layout pass the width is unknown; RebuildRows will lay out everything then.
        if (_layoutWidth > 0)
        {
            AppendRows(_rows, group);
            _scrubberTimer.Start();
        }
    }

    private static bool At(List<bool> list, int i, bool fallback) => i < list.Count ? list[i] : fallback;

    private static string MonthTitle(DateTime month)
    {
        var title = month.ToString("MMMM yyyy", RuCulture);
        return char.ToUpper(title[0], RuCulture) + title[1..];
    }

    // ---- Local library ----

    /// <summary>Reads the view from the local database; with <paramref name="keepPosition"/> existing tiles and scroll stay.</summary>
    private async Task LoadFromLibraryAsync(TimelineQuery query, bool keepPosition)
    {
        var version = ++_libraryLoadVersion;
        if (!keepPosition)
            StateChanged?.Invoke(this, new TimelineState(true, _all.Count, null));

        List<Core.Library.LibraryAsset> assets;
        try
        {
            assets = await AppServices.Library.QueryTimelineAsync(query);
        }
        catch (Exception ex)
        {
            StateChanged?.Invoke(this, new TimelineState(false, 0, T("Не удалось прочитать библиотеку: ") + ex.Message));
            return;
        }
        if (version != _libraryLoadVersion)
            return;

        Fill(assets, keepPosition, flatTitle: null);
        _loadedQuery = query;
        _fromLibrary = true;
    }

    /// <summary>
    /// Shows an explicit list (search results, a map area). With <paramref name="flatTitle"/> the order is kept
    /// in one section (e.g. by relevance), otherwise photos are grouped by month.
    /// </summary>
    public void ShowAssets(IReadOnlyList<Core.Library.LibraryAsset> assets, string? flatTitle = null)
    {
        _loadCts?.Cancel();
        ++_libraryLoadVersion;
        _loadedQuery = null;
        _loadedFrom = null;
        _fromLibrary = false;
        Fill(assets, keepPosition: false, flatTitle);
    }

    private void Fill(IReadOnlyList<Core.Library.LibraryAsset> assets, bool keepPosition, string? flatTitle)
    {
        _source = assets;
        _sourceTitle = flatTitle;
        if (_minRating is { } min)
            assets = assets.Where(a => Ratings.Get(a.Id) >= min).ToList();

        // Reuse tile objects so already decoded thumbnails don't flicker on refresh.
        var previous = keepPosition ? _all.ToDictionary(i => i.Id) : [];
        ClearSelection();
        _groups.Clear();
        _all.Clear();
        _index.Clear();

        PhotoGroup? current = flatTitle is null ? null : new PhotoGroup(flatTitle, []) { Month = DateTime.MinValue };
        if (current is not null)
            _groups.Add(current);
        string? currentMonth = null;
        foreach (var a in assets)
        {
            if (flatTitle is null)
            {
                var monthKey = a.LocalDateTime.Length >= 7 ? a.LocalDateTime[..7] : "0001-01";
                if (monthKey != currentMonth || current is null)
                {
                    currentMonth = monthKey;
                    var month = DateTime.TryParseExact(monthKey, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m) ? m : DateTime.MinValue;
                    current = new PhotoGroup(MonthTitle(month), []) { Month = month };
                    _groups.Add(current);
                }
            }

            if (previous.TryGetValue(a.Id, out var item))
            {
                item.IsFavorite = a.IsFavorite;
                item.Rating = Ratings.Get(a.Id);
            }
            else
                item = new PhotoItem(a.Id, a.IsVideo, a.IsFavorite, JustifiedLayout.ClampRatio(a.Ratio), a.Thumbhash);
            item.LocalDateTime = a.LocalDateTime;
            _index[item] = _all.Count;
            _all.Add(item);
            current!.Add(item);
        }
        if (flatTitle is not null && _all.Count == 0)
            _groups.Clear();

        EmptyState.Visibility = Ui.Visible(_all.Count == 0);
        RebuildRows(force: true, keepScroll: keepPosition);
        StateChanged?.Invoke(this, new TimelineState(false, _all.Count, null));
    }

    /// <summary>Hides all photos (e.g. the search page before anything is searched).</summary>
    public void Clear()
    {
        ShowAssets([]);
        EmptyState.Visibility = Visibility.Collapsed;
    }

    private async Task ReloadFromLibraryAsync()
    {
        if (_loadedQuery is not { } query || !AppServices.Library.HasData)
            return;
        await LoadFromLibraryAsync(query, keepPosition: true);
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Func<bool> action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => e.Handled = action();
        // Otherwise WinUI shows the shortcut ("Esc", "Ctrl+A"…) as a tooltip over the whole page.
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        KeyboardAccelerators.Add(accelerator);
    }

    private DispatcherQueueTimer CreateTimer(int milliseconds, Action tick)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => tick();
        return timer;
    }

    // ---- Justified layout ----

    private void AppendRows(IList<TimelineRow> rows, PhotoGroup group)
    {
        _sections.Add(new Section(group, group.Month.Year, rows.Count, _totalHeight));
        rows.Add(new HeaderRow(group.Title, Ru.Photos(group.Count), MonthSelection ? group : null));
        _totalHeight += HeaderRowHeight;

        var ratios = group.Select(i => i.Ratio).ToList();
        foreach (var row in JustifiedLayout.Compute(ratios, _layoutWidth, _layoutRowHeight, Spacing))
        {
            var height = Math.Floor(row.Height);
            var tiles = new List<PhotoTile>(row.Count);
            for (var i = row.Start; i < row.Start + row.Count; i++)
            {
                // Floor keeps rounding from pushing the last tile onto a new line.
                tiles.Add(new PhotoTile(group[i], Math.Floor(group[i].Ratio * row.Height), height));
            }
            rows.Add(new PhotoRow(tiles, height));
            _totalHeight += height + Spacing;
        }
    }

    private void RebuildRows(bool force = false, bool keepScroll = true)
    {
        _rowsNeedLayout |= force;
        var width = RowsList.ActualWidth - RowsList.Padding.Left - RowsList.Padding.Right - 2;
        if (width <= 0)
        {
            // A cached page can receive a different album before it has a measured width again.
            if (force && !keepScroll)
            {
                _rows.Clear();
                _sections.Clear();
                _totalHeight = 0;
                RedrawScrubber();
            }
            return;
        }
        if (!_rowsNeedLayout && Math.Abs(width - _layoutWidth) < 1 && _layoutRowHeight == s_rowHeight)
            return;

        // Keep roughly the same place in the library after the rows change.
        _scroller ??= VisualTree.FindDescendant<ScrollViewer>(RowsList);
        var progress = keepScroll && _scroller is { ScrollableHeight: > 0 } sv ? sv.VerticalOffset / sv.ScrollableHeight : 0;
        if (!keepScroll)
            _scroller?.ChangeView(null, 0, null, disableAnimation: true);

        _layoutWidth = width;
        _layoutRowHeight = s_rowHeight;
        _sections.Clear();
        _totalHeight = 0;
        var rows = new List<TimelineRow>();
        foreach (var group in _groups)
            AppendRows(rows, group);
        _rows = new ObservableCollection<TimelineRow>(rows);
        RowsList.ItemsSource = _rows;
        _rowsNeedLayout = false;
        RedrawScrubber();

        if (progress > 0 && _scroller is { } scroller)
        {
            scroller.UpdateLayout();
            scroller.ChangeView(null, progress * scroller.ScrollableHeight, null, disableAnimation: true);
        }
    }

    private void RowsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_rowsNeedLayout || _layoutWidth <= 0)
            RebuildRows();
        else if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1)
            _relayoutTimer.Start();
    }

    private void RowsList_Loaded(object sender, RoutedEventArgs e)
    {
        _scroller ??= VisualTree.FindDescendant<ScrollViewer>(RowsList);
        if (_scroller is not null)
            _scroller.ViewChanged += (_, _) => UpdateScrubberMarker();
        if (_rowsNeedLayout)
            RebuildRows();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
            return;
        var delta = e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        s_rowHeight = Math.Clamp(s_rowHeight + Math.Sign(delta) * RowHeightStep, MinRowHeight, MaxRowHeight);
        e.Handled = true;
        _relayoutTimer.Start();
    }

    // ---- Tiles: open, hover, select ----

    private void RowsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not PhotoRow row)
            return;
        foreach (var tile in row.Tiles)
        {
            if (args.InRecycleQueue)
                tile.Item.Unload();
            else
                tile.Item.Load();
        }
    }

    private (UIElement Tile, uint PointerId, Windows.Foundation.Point Start)? _albumDragPress;
    private string[]? _albumDragIds;

    private void Tile_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not UIElement tile || _loadedQuery is not { IsTrashed: false } ||
            e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
            return;

        var point = e.GetCurrentPoint(null);
        if (point.Properties.IsLeftButtonPressed && tile.CapturePointer(e.Pointer))
            _albumDragPress = (tile, e.Pointer.PointerId, point.Position);
    }

    private void Tile_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_albumDragPress is not { } press || !ReferenceEquals(press.Tile, sender) || press.PointerId != e.Pointer.PointerId ||
            sender is not FrameworkElement { DataContext: PhotoTile tile } || App.Window is not { } window)
            return;

        var point = e.GetCurrentPoint(null);
        if (!point.Properties.IsLeftButtonPressed)
        {
            ResetAlbumDrag();
            return;
        }

        if (_albumDragIds is null)
        {
            const double dragThreshold = 8;
            if (Math.Abs(point.Position.X - press.Start.X) < dragThreshold &&
                Math.Abs(point.Position.Y - press.Start.Y) < dragThreshold)
                return;
            _albumDragIds = _selected.Contains(tile.Item) ? _selected.Select(item => item.Id).ToArray() : [tile.Item.Id];
            window.BeginAlbumDrag(tile.Item.Thumbnail ?? tile.Item.Placeholder, _albumDragIds.Length);
        }

        window.UpdateAlbumDrag(point.Position);
        e.Handled = true;
    }

    private async void Tile_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_albumDragPress is not { } press || !ReferenceEquals(press.Tile, sender) || press.PointerId != e.Pointer.PointerId)
            return;

        var ids = _albumDragIds;
        ResetAlbumDrag();
        press.Tile.ReleasePointerCapture(e.Pointer);
        if (ids is null)
            return;

        e.Handled = true;
        if (App.Window is { } window)
            await window.DropInAlbumAsync(e.GetCurrentPoint(null).Position, ids);
    }

    private void Tile_PointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        SetHover(sender, false);
        if (_albumDragPress is { } press && ReferenceEquals(press.Tile, sender) && press.PointerId == e.Pointer.PointerId)
            ResetAlbumDrag();
    }

    private void ResetAlbumDrag()
    {
        if (_albumDragIds is not null)
            App.Window?.EndAlbumDrag();
        _albumDragPress = null;
        _albumDragIds = null;
    }

    /// <summary>Right click on a photo: menu with "copy to the clipboard".</summary>
    private void Tile_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: PhotoTile tile } element)
            return;
        e.Handled = true;
        PhotoClipboard.ShowMenu(element, e.GetPosition(element), tile.Item.Id, tile.Item.VideoVisibility == Visibility.Visible);
    }

    private void Tile_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is not Panel { DataContext: PhotoTile tile } panel)
            return;

        // While something is selected (or with Ctrl/Shift held) a click selects instead of opening.
        if (_selected.Count > 0 || IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Shift))
        {
            ToggleSelection(tile.Item);
            return;
        }

        var pending = (Item: tile.Item, Image: panel.Children.OfType<Image>().FirstOrDefault(i => i.Tag is "photo"));
        if (!_index.TryGetValue(pending.Item, out var index))
            return;
        if (pending.Image is { } image)
        {
            try { ConnectedAnimationService.GetForCurrentView().PrepareToAnimate(OpenAnimationKey, image); }
            catch (Exception) { /* animation is cosmetic */ }
        }
        PhotoInvoked?.Invoke(this, new ViewerArgs(_all.Select(i => i.Id).ToList(), index));
    }

    private void Check_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PhotoTile tile })
            ToggleSelection(tile.Item);
        e.Handled = true;
    }

    private void Tile_PointerEntered(object sender, PointerRoutedEventArgs e) => SetHover(sender, true);

    private void Tile_PointerExited(object sender, PointerRoutedEventArgs e) => SetHover(sender, false);

    private static void SetHover(object sender, bool on)
    {
        if (sender is not Panel { DataContext: PhotoTile tile } panel)
            return;
        foreach (var child in panel.Children.OfType<FrameworkElement>())
        {
            if (child.Tag is "hover")
                child.Opacity = on ? 1 : 0;
            else if (child.Tag is "check")
                child.Opacity = on || tile.Item.IsSelected ? 1 : 0;
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private void ToggleSelection(PhotoItem item)
    {
        if (!_index.TryGetValue(item, out var index))
            return;

        if (IsKeyDown(VirtualKey.Shift) && _anchor >= 0 && _anchor < _all.Count)
        {
            // Shift: select the whole range from the last clicked photo.
            for (var i = Math.Min(_anchor, index); i <= Math.Max(_anchor, index); i++)
                SetSelected(_all[i], true);
        }
        else
        {
            SetSelected(item, !item.IsSelected);
            _anchor = index;
        }
        UpdateSelectionBar();
    }

    private void SetSelected(PhotoItem item, bool on)
    {
        item.IsSelected = on;
        if (on) _selected.Add(item);
        else _selected.Remove(item);
    }

    private void ClearSelection()
    {
        foreach (var item in _selected)
            item.IsSelected = false;
        _selected.Clear();
        _anchor = -1;
        UpdateSelectionBar();
    }

    private void ClearSelection_Click(object sender, RoutedEventArgs e) => ClearSelection();

    /// <summary>All photos currently shown, in display order (e.g. to cull the whole view).</summary>
    public IReadOnlyList<string> AllIds => _all.Select(i => i.Id).ToList();
    private void Cull_Click(object sender, RoutedEventArgs e)
    {
        // Keep the on-screen order rather than the click order.
        var ids = _all.Where(i => i.IsSelected).Select(i => i.Id).ToList();
        ClearSelection();
        App.Window?.Navigate(typeof(Views.CullPage), new CullArgs(ids, Ru.Photos(ids.Count)));
    }

    private void UpdateSelectionBar()
    {
        if (MonthSelection && _rows is not null)
        {
            foreach (var header in _rows.OfType<HeaderRow>())
                header.IsSelected = header.Group is { Count: > 0 } g && g.All(i => i.IsSelected);
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        SelectionBar.Visibility = _selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_selected.Count == 0)
            return;

        SelectionText.Text = T("Выбрано: ") + _selected.Count.ToString("N0", RuCulture);
        var query = _loadedQuery ?? TimelineQuery.AllPhotos;
        var inTrash = query.IsTrashed;
        var allFavorite = _selected.All(i => i.IsFavorite);

        FavoriteButton.Visibility = Ui.Collapsed(inTrash);
        FavoriteIcon.Glyph = allFavorite ? "" : "";
        FavoriteText.Text = allFavorite ? T("Убрать из избранного") : T("В избранное");
        AlbumButton.Visibility = Ui.Collapsed(inTrash);
        RemoveFromAlbumButton.Visibility = Ui.Visible(query.AlbumId is not null);
        AlbumCoverButton.Visibility = Ui.Visible(query.AlbumId is not null && _selected.Count == 1);
        ArchiveButton.Visibility = Ui.Collapsed(inTrash);
        ArchiveText.Text = query.Visibility == "archive" ? T("Вернуть из архива") : T("В архив");
        TrashButton.Visibility = Ui.Collapsed(inTrash);
        RestoreButton.Visibility = Ui.Visible(inTrash);
    }

    // ---- Selection actions ----

    /// <summary>Applies an action to the selection through the library (works offline: queued until reconnect).</summary>
    private Task RunActionAsync(string kind, string doneMessage, bool removeFromView, bool? flag = null, string? value = null) =>
        RunAsync(ids => AppServices.Library.ApplyAsync(new LibraryOp(kind, ids, flag, value)), doneMessage, removeFromView);

    private async Task RunAsync(Func<string[], Task> action, string doneMessage, bool removeFromView)
    {
        if (_selected.Count == 0)
            return;

        var items = _selected.ToList();
        SelectionBar.IsHitTestVisible = false;
        try
        {
            await action(items.Select(i => i.Id).ToArray());
            var offline = AppServices.Connection.Client is null;
            ShowToast(doneMessage + (offline ? T(" (отправится на сервер при подключении)") : ""), InfoBarSeverity.Success);
            if (removeFromView)
                RemoveItems(items);
            else
                ClearSelection();
        }
        catch (Exception ex)
        {
            ShowToast(T("Не получилось: ") + ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SelectionBar.IsHitTestVisible = true;
        }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var makeFavorite = !_selected.All(i => i.IsFavorite);
        var count = _selected.Count;
        var inFavoritesView = _loadedQuery?.IsFavorite == true;
        await RunActionAsync(LibraryOp.Favorite,
            makeFavorite ? F("{0} добавлено в избранное", Ru.Photos(count)) : F("{0} убрано из избранного", Ru.Photos(count)),
            removeFromView: inFavoritesView && !makeFavorite, flag: makeFavorite);
    }

    private async void Archive_Click(object sender, RoutedEventArgs e)
    {
        var query = _loadedQuery ?? TimelineQuery.AllPhotos;
        var unarchive = query.Visibility == "archive";
        var count = _selected.Count;
        await RunActionAsync(LibraryOp.Visibility,
            unarchive ? F("{0} возвращено в ленту", Ru.Photos(count)) : F("{0} перенесено в архив", Ru.Photos(count)),
            removeFromView: unarchive || query.Visibility == "timeline", value: unarchive ? "timeline" : "archive");
    }

    private async void Trash_Click(object sender, RoutedEventArgs e)
    {
        var count = _selected.Count;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Переместить в корзину?"),
            Content = F("{0} будет перемещено в корзину Immich. Их можно восстановить, пока корзина не очищена.", Ru.Photos(count)),
            PrimaryButtonText = T("В корзину"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        await RunActionAsync(LibraryOp.Trash, F("{0} перемещено в корзину", Ru.Photos(count)), removeFromView: true);
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        var count = _selected.Count;
        await RunActionAsync(LibraryOp.Restore, F("{0} восстановлено", Ru.Photos(count)), removeFromView: true);
    }

    private async void AlbumCover_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedQuery?.AlbumId is not { } albumId || _selected.Count != 1)
            return;
        await RunActionAsync(LibraryOp.AlbumCover, T("Обложка альбома обновлена"), removeFromView: false, value: albumId);
    }

    private async void RemoveFromAlbum_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedQuery?.AlbumId is not { } albumId)
            return;
        var count = _selected.Count;
        await RunActionAsync(LibraryOp.AlbumRemove,
            F("{0} убрано из альбома", Ru.Photos(count)),
            removeFromView: true, value: albumId);
    }

    private async void AlbumFlyout_Opening(object sender, object e)
    {
        AlbumFlyout.Items.Clear();
        var create = new MenuFlyoutItem
        {
            Text = T("Новый альбом…"),
            Icon = new FontIcon { Glyph = "" },
            IsEnabled = AppServices.Connection.Client is not null, // creating an album needs the server
        };
        create.Click += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () => await CreateAlbumAsync());
        AlbumFlyout.Items.Add(create);

        try
        {
            var albums = (await AppServices.Library.GetAlbumsAsync())
                .Where(a => !a.Shared)
                .OrderByDescending(a => a.LastModifiedAssetTimestamp ?? a.UpdatedAt ?? DateTime.MinValue)
                .Take(15)
                .ToList();
            if (albums.Count > 0)
                AlbumFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var album in albums)
            {
                var item = new MenuFlyoutItem { Text = album.AlbumName };
                item.Click += async (_, _) =>
                {
                    var count = _selected.Count;
                    await RunActionAsync(LibraryOp.AlbumAdd, F("{0} добавлено в «{1}»", Ru.Photos(count), album.AlbumName),
                        removeFromView: false, value: album.Id);
                };
                AlbumFlyout.Items.Add(item);
            }
        }
        catch (Exception)
        {
            // The "new album" entry still works; the list is a convenience.
        }
    }

    private async Task CreateAlbumAsync()
    {
        var nameBox = new TextBox { PlaceholderText = T("Название альбома") };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Новый альбом"),
            Content = nameBox,
            PrimaryButtonText = T("Создать"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(nameBox.Text))
            return;

        var name = nameBox.Text.Trim();
        var count = _selected.Count;
        await RunAsync(async ids =>
        {
            if (AppServices.Connection.Client is not { } client)
                throw new InvalidOperationException(T("нужна связь с сервером"));
            await client.CreateAlbumAsync(name, ids);
            _ = AppServices.Library.SyncNowAsync(); // bring the new album into the local library
        }, F("Создан альбом «{0}» ({1})", name, Ru.Photos(count)), removeFromView: false);
    }

    /// <summary>Drops photos that no longer belong to this view (archived, trashed, …) and re-lays out the rows.</summary>
    private void RemoveItems(IReadOnlyCollection<PhotoItem> items)
    {
        var gone = items.ToHashSet();
        foreach (var group in _groups)
            group.RemoveAll(gone.Contains);
        _groups.RemoveAll(g => g.Count == 0);

        _all.RemoveAll(gone.Contains);
        _index.Clear();
        for (var i = 0; i < _all.Count; i++)
            _index[_all[i]] = i;

        ClearSelection();
        RebuildRows(force: true);
        EmptyState.Visibility = Ui.Visible(_all.Count == 0);
        StateChanged?.Invoke(this, new TimelineState(false, _all.Count, null));
    }

    private void ShowToast(string message, InfoBarSeverity severity)
    {
        Toast.Severity = severity;
        Toast.Message = message;
        Toast.IsOpen = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ---- Year scrubber ----

    private void Scrubber_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawScrubber();

    private void RedrawScrubber()
    {
        // Measured from the list: the scrubber itself has no height while it is collapsed.
        var height = RowsList.ActualHeight - Scrubber.Margin.Top - Scrubber.Margin.Bottom;
        var visible = _sections.Count > 1 && _totalHeight > RowsList.ActualHeight * 2 && height > 0;
        Scrubber.Visibility = Ui.Visible(visible);
        ScrubberLabels.Children.Clear();
        if (!visible)
            return;

        var labelStyle = (Style)Resources["ScrubberYearLabelStyle"];
        var lastYear = int.MinValue;
        var lastY = double.NegativeInfinity;
        foreach (var section in _sections)
        {
            if (section.Year == lastYear)
                continue;
            lastYear = section.Year;
            // Clamp first: near the bottom edge the clamped label could otherwise land on the previous one.
            var y = Math.Min(section.Offset / _totalHeight * height, height - 16);
            if (y - lastY < 18)
                continue; // too close to the previous year label
            lastY = y;

            var label = new TextBlock
            {
                Text = section.Year.ToString(CultureInfo.InvariantCulture),
                Width = 56,
                TextAlignment = TextAlignment.Right,
                FontSize = 11,
                Style = labelStyle,
            };
            Canvas.SetTop(label, y);
            ScrubberLabels.Children.Add(label);
        }
        UpdateScrubberMarker();
    }

    private void UpdateScrubberMarker()
    {
        if (_sections.Count == 0 || _totalHeight <= 0 || RowsList.ItemsPanelRoot is not ItemsStackPanel panel)
            return;
        var first = Math.Max(panel.FirstVisibleIndex, 0);
        var section = SectionForRow(first);
        var height = RowsList.ActualHeight - Scrubber.Margin.Top - Scrubber.Margin.Bottom;
        ScrubberMarkerOffset.Y = section.Offset / _totalHeight * height;
    }

    private Section SectionForRow(int rowIndex)
    {
        var result = _sections[0];
        foreach (var s in _sections)
        {
            if (s.RowIndex > rowIndex)
                break;
            result = s;
        }
        return result;
    }

    private Section SectionAt(double y)
    {
        var target = Math.Clamp(y / Scrubber.ActualHeight, 0, 1) * _totalHeight;
        var result = _sections[0];
        foreach (var s in _sections)
        {
            if (s.Offset > target)
                break;
            result = s;
        }
        return result;
    }

    private void Scrubber_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _scrubbing = Scrubber.CapturePointer(e.Pointer);
        ScrubTo(e.GetCurrentPoint(Scrubber).Position.Y, jump: true);
        e.Handled = true;
    }

    private void Scrubber_PointerMoved(object sender, PointerRoutedEventArgs e) =>
        ScrubTo(e.GetCurrentPoint(Scrubber).Position.Y, jump: _scrubbing);

    private void Scrubber_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _scrubbing = false;
        Scrubber.ReleasePointerCapture(e.Pointer);
    }

    private void Scrubber_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _scrubbing = false;

    private void Scrubber_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_scrubbing)
            ScrubberBubble.Visibility = Visibility.Collapsed;
    }

    /// <summary>Shows the month under the pointer and, when <paramref name="jump"/>, scrolls to it.</summary>
    private void ScrubTo(double y, bool jump)
    {
        if (_sections.Count == 0)
            return;
        var section = SectionAt(y);
        ScrubberBubbleText.Text = section.Group.Title;
        ScrubberBubble.Visibility = Visibility.Visible;
        ScrubberBubbleOffset.Y = Math.Clamp(y - 16, 0, Math.Max(0, Scrubber.ActualHeight - 32));

        if (jump && section.RowIndex < _rows.Count)
            RowsList.ScrollIntoView(_rows[section.RowIndex], ScrollIntoViewAlignment.Leading);
    }
}
