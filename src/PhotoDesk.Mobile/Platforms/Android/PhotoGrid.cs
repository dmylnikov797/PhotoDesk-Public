using Android.Content;
using Android.Graphics.Drawables;
using Android.Views;
using Android.Widget;
using AndroidX.RecyclerView.Widget;
using Bumptech.Glide;
using Bumptech.Glide.Load.Engine;
using Bumptech.Glide.Load.Model;
using Bumptech.Glide.Request;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using PhotoDesk.Mobile.Pages;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using AView = Android.Views.View;
using Color = Android.Graphics.Color;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile;

/// <summary>
/// The photo grid, drawn by Android itself: a RecyclerView (only the rows on screen exist, recycled while scrolling)
/// with month titles and day lines across the full width, and thumbnails loaded by Glide — sized to the tile, kept in
/// memory and on disk, cancelled when a tile scrolls away. Thumbnails already in PhotoDesk's cache come from the file;
/// the others straight from Immich (with the session key), so scrolling never waits for the app's own code.
/// Two fingers change the number of columns (remembered); a handle on the right edge, with the month beside it, runs
/// through years of photos at once; the circle by a day selects the whole day.
/// </summary>
public sealed class PhotoGrid : Microsoft.Maui.Controls.View
{
    public const int MinColumns = 3;
    public const int MaxColumns = 7;
    private const string ColumnsKey = "grid-columns";

    /// <summary>The number of columns, as last set with two fingers (4 at first).</summary>
    public static int Columns
    {
        get => Math.Clamp(Preferences.Get(ColumnsKey, 4), MinColumns, MaxColumns);
        set => Preferences.Set(ColumnsKey, Math.Clamp(value, MinColumns, MaxColumns));
    }

    public IReadOnlyList<LibraryAsset> Assets { get; private set; } = [];

    /// <summary>A photo was tapped (its index in <see cref="Assets"/>), outside of selecting.</summary>
    public event Action<int>? Tapped;

    /// <summary>The selection changed (a long press starts it, taps then add and remove photos).</summary>
    public event Action? SelectionChanged;

    /// <summary>Selected photos, by index in <see cref="Assets"/>; empty when not selecting.</summary>
    public HashSet<int> Selected { get; } = [];

    public bool IsSelecting => Selected.Count > 0;

    private Microsoft.Maui.Controls.View? _header;

    /// <summary>
    /// A view shown as the grid's first row, across its width, scrolling away with the photos (the memories and
    /// birthdays strip of the timeline). Null: none.
    /// </summary>
    public Microsoft.Maui.Controls.View? Header
    {
        get => _header;
        set
        {
            if (_header is not null)
                RemoveLogicalChild(_header);
            _header = value;
            if (value is not null)
                AddLogicalChild(value);
            (Handler as PhotoGridHandler)?.UpdateHeader();
        }
    }

    public void Show(IReadOnlyList<LibraryAsset> assets)
    {
        Assets = assets;
        Selected.Clear();
        (Handler as PhotoGridHandler)?.Reload();
    }

    public void ClearSelection()
    {
        Selected.Clear();
        (Handler as PhotoGridHandler)?.Refresh();
        SelectionChanged?.Invoke();
    }

    internal void OnTapped(int index)
    {
        if (!IsSelecting)
        {
            Tapped?.Invoke(index);
            return;
        }
        if (!Selected.Remove(index))
            Selected.Add(index);
        SelectionChanged?.Invoke();
    }

    internal void OnLongPressed(int index)
    {
        Selected.Add(index);
        SelectionChanged?.Invoke();
    }

    /// <summary>The circle by a day: selects all its photos, or unselects them when all were selected.</summary>
    internal void OnDayToggled(int first, int count)
    {
        var all = Enumerable.Range(first, count).All(Selected.Contains);
        for (var i = first; i < first + count; i++)
        {
            if (all)
                Selected.Remove(i);
            else
                Selected.Add(i);
        }
        (Handler as PhotoGridHandler)?.Refresh();
        SelectionChanged?.Invoke();
    }
}

public sealed class PhotoGridHandler() : ViewHandler<PhotoGrid, FrameLayout>(PropertyMapper)
{
    private static readonly IPropertyMapper<PhotoGrid, PhotoGridHandler> PropertyMapper = new PropertyMapper<PhotoGrid, PhotoGridHandler>(ViewMapper);
    private GridAdapter? _adapter;
    private GridLayoutManager? _layout;

    protected override FrameLayout CreatePlatformView()
    {
        var frame = new GridFrame(Context, () => _adapter?.NotifyDataSetChanged());
        var list = new RecyclerView(Context);
        _layout = new GridLayoutManager(Context, PhotoGrid.Columns);
        _adapter = new GridAdapter(Context, i => VirtualView?.OnTapped(i), i => VirtualView?.OnLongPressed(i),
            i => VirtualView?.Selected.Contains(i) == true, (first, count) => VirtualView?.OnDayToggled(first, count));
        _layout.SetSpanSizeLookup(new HeaderSpans(_adapter, _layout));
        list.SetLayoutManager(_layout);
        list.SetAdapter(_adapter);
        list.SetItemViewCacheSize(40);
        list.HasFixedSize = true;
        list.AddOnItemTouchListener(new PinchToColumns(Context, _layout, _adapter));
        frame.AddView(list, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        frame.AddView(new Scrubber(Context, list, _layout, _adapter), new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        return frame;
    }

    protected override void ConnectHandler(FrameLayout platformView)
    {
        base.ConnectHandler(platformView);
        UpdateHeader();
        Reload();
    }

    /// <summary>The grid takes all the room it is given (measured "at most", a frame would shrink to its content).</summary>
    public override Size GetDesiredSize(double widthConstraint, double heightConstraint)
    {
        var measured = base.GetDesiredSize(widthConstraint, heightConstraint); // measures the Android views too
        return new(double.IsInfinity(widthConstraint) ? measured.Width : widthConstraint,
            double.IsInfinity(heightConstraint) ? measured.Height : heightConstraint);
    }

    /// <summary>Measured again at the final size before being placed, so the grid inside fills the whole frame.</summary>
    public override void PlatformArrange(Rect frame)
    {
        var width = (int)Context.ToPixels(frame.Width);
        var height = (int)Context.ToPixels(frame.Height);
        PlatformView.Measure(Android.Views.View.MeasureSpec.MakeMeasureSpec(width, MeasureSpecMode.Exactly),
            Android.Views.View.MeasureSpec.MakeMeasureSpec(height, MeasureSpecMode.Exactly));
        base.PlatformArrange(frame);
    }

    public void UpdateHeader() =>
        _adapter?.SetTop(VirtualView?.Header is { } header && MauiContext is { } context ? header.ToPlatform(context) : null);

    public void Reload() => _adapter?.SetAssets(VirtualView?.Assets ?? []);

    /// <summary>Redraws the tiles (the selection marks) without rebuilding the rows.</summary>
    public void Refresh() => _adapter?.NotifyDataSetChanged();

    /// <summary>The grid's frame: when the phone switches between light and dark, the titles are coloured again.</summary>
    private sealed class GridFrame(Context context, Action themeChanged) : FrameLayout(context)
    {
        protected override void OnConfigurationChanged(Android.Content.Res.Configuration? newConfig)
        {
            base.OnConfigurationChanged(newConfig);
            themeChanged();
        }
    }

    private sealed class HeaderSpans(GridAdapter adapter, GridLayoutManager layout) : GridLayoutManager.SpanSizeLookup
    {
        public override int GetSpanSize(int position) => adapter.IsHeader(position) ? layout.SpanCount : 1;
    }

    /// <summary>Two fingers apart: bigger photos (fewer columns); together: more columns.</summary>
    private sealed class PinchToColumns : RecyclerView.SimpleOnItemTouchListener
    {
        private readonly ScaleGestureDetector _detector;
        private bool _scaling;
        private float _factor = 1f;

        public PinchToColumns(Context context, GridLayoutManager layout, GridAdapter adapter) =>
            _detector = new ScaleGestureDetector(context, new Listener(this, layout, adapter));

        public override bool OnInterceptTouchEvent(RecyclerView rv, MotionEvent e)
        {
            _detector.OnTouchEvent(e);
            return _scaling || e.PointerCount > 1;
        }

        public override void OnTouchEvent(RecyclerView rv, MotionEvent e) => _detector.OnTouchEvent(e);

        private sealed class Listener(PinchToColumns owner, GridLayoutManager layout, GridAdapter adapter) : ScaleGestureDetector.SimpleOnScaleGestureListener
        {
            public override bool OnScaleBegin(ScaleGestureDetector detector)
            {
                owner._scaling = true;
                owner._factor = 1f;
                return true;
            }

            public override bool OnScale(ScaleGestureDetector detector)
            {
                owner._factor *= detector.ScaleFactor;
                var columns = layout.SpanCount;
                var next = owner._factor > 1.25f ? columns - 1 : owner._factor < 0.8f ? columns + 1 : columns;
                if (next != columns && next is >= PhotoGrid.MinColumns and <= PhotoGrid.MaxColumns)
                {
                    PhotoGrid.Columns = next;
                    layout.SpanCount = next;
                    adapter.NotifyDataSetChanged();
                    owner._factor = 1f;
                }
                return true;
            }

            public override void OnScaleEnd(ScaleGestureDetector detector) => owner._scaling = false;
        }
    }
}

/// <summary>
/// Rows of the grid: the top view (<see cref="GridAdapter.TopRow"/>), a month title (<see cref="GridAdapter.MonthRow"/>),
/// a day line (<see cref="GridAdapter.DayRow"/>: its photos are <see cref="First"/>…, <see cref="Count"/> of them) or a
/// photo (its index).
/// </summary>
internal readonly record struct GridRow(int Asset, string? Title, int First = 0, int Count = 0);

internal sealed class GridAdapter(Context context, Action<int> tapped, Action<int> longPressed, Func<int, bool> isSelected,
    Action<int, int> dayToggled) : RecyclerView.Adapter
{
    private const int MonthType = 0;
    private const int PhotoType = 1;
    private const int TopType = 2;
    private const int DayType = 3;
    public const int TopRow = -2;
    public const int MonthRow = -1;
    public const int DayRow = -3;
    private static System.Globalization.CultureInfo Ru => Core.Lang.Culture;

    private List<GridRow> _rows = [];
    private List<int> _monthRows = [];
    private IReadOnlyList<LibraryAsset> _assets = [];
    private AView? _top;
    private readonly ColorDrawable _placeholder = new(Theme.SurfaceContainerHigh.Light.ToPlatform());
    private readonly float _dp = context.Resources!.DisplayMetrics!.Density;
    private readonly int _gap = (int)(2 * context.Resources!.DisplayMetrics!.Density);

    /// <summary>A theme colour for the theme the phone is in now.</summary>
    private Color Of(Tone tone) => (IsNight ? tone.Dark : tone.Light).ToPlatform();

    /// <summary>The phone is in its dark theme (checked at each bind: the theme can change while the app is open).</summary>
    private bool IsNight =>
        (context.Resources!.Configuration!.UiMode & Android.Content.Res.UiMode.NightMask) == Android.Content.Res.UiMode.NightYes;

    /// <summary>The view of the first row (or none); the rows are rebuilt.</summary>
    public void SetTop(AView? top)
    {
        if (top == _top)
            return;
        _top = top;
        SetAssets(_assets);
    }

    public void SetAssets(IReadOnlyList<LibraryAsset> assets)
    {
        _assets = assets;
        var rows = new List<GridRow>(assets.Count + 800);
        var months = new List<int>();
        if (_top is not null)
            rows.Add(new GridRow(TopRow, null));
        string? month = null;
        var i = 0;
        while (i < assets.Count)
        {
            var key = assets[i].LocalDateTime.Length >= 7 ? assets[i].LocalDateTime[..7] : "";
            if (key != month)
            {
                month = key;
                months.Add(rows.Count);
                rows.Add(new GridRow(MonthRow, MonthTitle(key)));
            }
            var day = assets[i].LocalDateTime.Length >= 10 ? assets[i].LocalDateTime[..10] : "";
            var first = i;
            while (i < assets.Count && (assets[i].LocalDateTime.Length >= 10 ? assets[i].LocalDateTime[..10] : "") == day)
                i++;
            rows.Add(new GridRow(DayRow, DayTitle(day), first, i - first));
            for (var j = first; j < i; j++)
                rows.Add(new GridRow(j, null));
        }
        _rows = rows;
        _monthRows = months;
        NotifyDataSetChanged();
    }

    public bool IsHeader(int position) => position < _rows.Count && _rows[position].Asset < 0;

    /// <summary>The month a row belongs to ("Июнь 2019"), for the fast-scroll handle.</summary>
    public string? MonthAt(int position)
    {
        var at = _monthRows.BinarySearch(position);
        if (at < 0)
            at = ~at - 1;
        return at >= 0 ? _rows[_monthRows[at]].Title : null;
    }

    public override int ItemCount => _rows.Count;

    public override int GetItemViewType(int position) => position < _rows.Count ? _rows[position].Asset switch
    {
        TopRow => TopType,
        MonthRow => MonthType,
        DayRow => DayType,
        _ => PhotoType,
    } : PhotoType;

    public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
    {
        var pad = (int)(12 * _dp);
        switch (viewType)
        {
            case TopType:
                return new TopHolder(new FrameLayout(context) { LayoutParameters = new RecyclerView.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) });
            case MonthType:
            {
                var text = new TextView(context) { TextSize = 20 };
                text.SetTypeface(text.Typeface, Android.Graphics.TypefaceStyle.Bold);
                text.SetPadding(pad + pad / 3, pad * 3 / 2, pad, 0);
                return new MonthHolder(text);
            }
            case DayType:
            {
                var line = new LinearLayout(context) { Orientation = Orientation.Horizontal };
                line.SetGravity(GravityFlags.CenterVertical);
                line.SetPadding(pad + pad / 3, pad / 2, pad / 2, pad / 3);
                var text = new TextView(context) { TextSize = 14 };
                line.AddView(text, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1));
                var circle = new ImageView(context);
                var size = (int)(40 * _dp);
                var inner = (int)(8 * _dp);
                circle.SetPadding(inner, inner, inner, inner);
                line.AddView(circle, new LinearLayout.LayoutParams(size, size));
                var holder = new DayHolder(line, text, circle);
                circle.Click += (_, _) =>
                {
                    var position = holder.BindingAdapterPosition;
                    if (position >= 0 && position < _rows.Count && _rows[position].Asset == DayRow)
                        dayToggled(_rows[position].First, _rows[position].Count);
                };
                return holder;
            }
        }
        var tile = new SquareFrame(context);
        tile.SetPadding(_gap / 2, _gap / 2, _gap / 2, _gap / 2);
        var image = new ImageView(context);
        image.SetScaleType(ImageView.ScaleType.CenterCrop);
        tile.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        var badgeSize = (int)(18 * _dp);
        var video = Badge(Resource.Drawable.ic_play_w, badgeSize, GravityFlags.Top | GravityFlags.End);
        var heart = Badge(Resource.Drawable.ic_heart_w, badgeSize, GravityFlags.Bottom | GravityFlags.Start);
        tile.AddView(video.View, video.Params);
        tile.AddView(heart.View, heart.Params);
        // Selected: the photo dimmed in the accent colour, a tick in a round badge.
        var mark = new FrameLayout(context) { Visibility = ViewStates.Gone };
        mark.SetBackgroundColor(Color.Argb(0x66, 0x4F, 0x46, 0xE5));
        var tickSize = (int)(26 * _dp);
        var tick = new ImageView(context);
        tick.SetImageResource(Resource.Drawable.ic_check_w);
        var round = new GradientDrawable();
        round.SetShape(ShapeType.Oval);
        round.SetColor(Theme.Brand.Light.ToPlatform());
        tick.Background = round;
        tick.SetPadding(tickSize / 6, tickSize / 6, tickSize / 6, tickSize / 6);
        var tickParams = new FrameLayout.LayoutParams(tickSize, tickSize, GravityFlags.Top | GravityFlags.Start);
        tickParams.SetMargins(tickSize / 4, tickSize / 4, 0, 0);
        mark.AddView(tick, tickParams);
        tile.AddView(mark, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        var photo = new PhotoHolder(tile, image, video.View, heart.View, mark);
        tile.Click += (_, _) =>
        {
            var position = photo.BindingAdapterPosition;
            if (position >= 0 && position < _rows.Count && _rows[position].Asset >= 0)
            {
                tapped(_rows[position].Asset);
                NotifyItemChanged(position);
            }
        };
        tile.LongClick += (_, _) =>
        {
            var position = photo.BindingAdapterPosition;
            if (position >= 0 && position < _rows.Count && _rows[position].Asset >= 0)
            {
                longPressed(_rows[position].Asset);
                NotifyItemChanged(position);
            }
        };
        return photo;
    }

    private (ImageView View, FrameLayout.LayoutParams Params) Badge(int drawable, int size, GravityFlags gravity)
    {
        var view = new ImageView(context);
        view.SetImageResource(drawable);
        var margin = size / 3;
        var p = new FrameLayout.LayoutParams(size, size, gravity);
        p.SetMargins(margin, margin, margin, margin);
        return (view, p);
    }

    public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
    {
        var row = _rows[position];
        switch (holder)
        {
            case TopHolder top:
                // The one top view moves into whichever holder shows it.
                if (_top is not null && _top.Parent != top.Frame)
                {
                    (_top.Parent as ViewGroup)?.RemoveView(_top);
                    top.Frame.RemoveAllViews();
                    top.Frame.AddView(_top, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));
                }
                return;
            case MonthHolder month:
                month.Text.Text = row.Title;
                month.Text.SetTextColor(Of(Theme.OnSurface));
                return;
            case DayHolder day:
                day.Text.Text = row.Title;
                day.Text.SetTextColor(Of(Theme.OnSurfaceVariant));
                var all = row.Count > 0 && Enumerable.Range(row.First, row.Count).All(isSelected);
                day.Circle.SetImageResource(all ? Resource.Drawable.ic_selected : IsNight ? Resource.Drawable.ic_select_d : Resource.Drawable.ic_select_l);
                return;
        }
        var h = (PhotoHolder)holder;
        _placeholder.Color = Of(Theme.SurfaceContainerHigh);
        var asset = _assets[row.Asset];
        h.Video.Visibility = asset.IsVideo ? ViewStates.Visible : ViewStates.Gone;
        h.Mark.Visibility = isSelected(row.Asset) ? ViewStates.Visible : ViewStates.Gone;
        h.Heart.Visibility = asset.IsFavorite ? ViewStates.Visible : ViewStates.Gone;
        Glide.With(context).Clear(h.Image);
        h.Image.SetImageDrawable(_placeholder);
        _ = LoadTileAsync(h, asset.Id, ++h.Generation);
    }

    private async Task LoadTileAsync(PhotoHolder holder, string id, int generation)
    {
        try
        {
            var path = await Phone.Media.GetFileAsync(id, MediaKind.Thumbnail);
            if (path is null || generation != holder.Generation || holder.Image.Handle == IntPtr.Zero) return;
            Glide.With(context).Load(new Java.IO.File(path))
                .Apply(new RequestOptions().CenterCrop().Placeholder(_placeholder).SetDiskCacheStrategy(DiskCacheStrategy.None!))
                .Into(holder.Image);
        }
        catch (Exception) { /* Leave the placeholder if the activity closed or the image is unavailable. */ }
    }

    private static string MonthTitle(string yearMonth)
    {
        if (!DateTime.TryParseExact(yearMonth, "yyyy-MM", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var month))
            return T("Без даты");
        var name = Ru.DateTimeFormat.GetMonthName(month.Month);
        name = char.ToUpper(name[0]) + name[1..];
        return month.Year == DateTime.Now.Year ? name : $"{name} {month.Year}";
    }

    /// <summary>"Сб, 7 ноября" — the day line under a month.</summary>
    private static string DayTitle(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            return "";
        var text = day.ToString(Core.Lang.IsRussian ? "ddd, d MMMM" : "ddd, MMMM d", Ru);
        return char.ToUpper(text[0]) + text[1..];
    }

    private sealed class TopHolder(FrameLayout frame) : RecyclerView.ViewHolder(frame)
    {
        public FrameLayout Frame { get; } = frame;
    }

    private sealed class MonthHolder(TextView text) : RecyclerView.ViewHolder(text)
    {
        public TextView Text { get; } = text;
    }

    private sealed class DayHolder(AView line, TextView text, ImageView circle) : RecyclerView.ViewHolder(line)
    {
        public TextView Text { get; } = text;
        public ImageView Circle { get; } = circle;
    }

    private sealed class PhotoHolder(AView tile, ImageView image, ImageView video, ImageView heart, AView mark) : RecyclerView.ViewHolder(tile)
    {
        public int Generation;
        public AView Mark { get; } = mark;
        public ImageView Image { get; } = image;
        public ImageView Video { get; } = video;
        public ImageView Heart { get; } = heart;
    }

    /// <summary>A tile as tall as it is wide.</summary>
    private sealed class SquareFrame(Context context) : FrameLayout(context)
    {
        protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec) =>
            base.OnMeasure(widthMeasureSpec, widthMeasureSpec);
    }
}

/// <summary>
/// The fast-scroll handle on the grid's right edge: it appears while scrolling (in long grids), and dragging it runs
/// through the whole library, with the month at the finger shown beside it. Touches anywhere else go to the grid.
/// </summary>
internal sealed class Scrubber : FrameLayout
{
    private const int MinRows = 150;
    private readonly RecyclerView _list;
    private readonly GridLayoutManager _layout;
    private readonly GridAdapter _adapter;
    private readonly AView _thumb;
    private readonly TextView _bubble;
    private readonly int _thumbHeight;
    private readonly int _touchWidth;
    private readonly Java.Lang.IRunnable _hide;
    private bool _dragging;

    public Scrubber(Context context, RecyclerView list, GridLayoutManager layout, GridAdapter adapter) : base(context)
    {
        _list = list;
        _layout = layout;
        _adapter = adapter;
        var dp = context.Resources!.DisplayMetrics!.Density;
        _thumbHeight = (int)(48 * dp);
        _touchWidth = (int)(44 * dp);

        _thumb = new AView(context) { Alpha = 0 };
        var pill = new GradientDrawable();
        pill.SetCornerRadius(4 * dp);
        pill.SetColor(Theme.Brand.Light.ToPlatform());
        _thumb.Background = pill;
        var thumbParams = new LayoutParams((int)(6 * dp), _thumbHeight, GravityFlags.Top | GravityFlags.End) { RightMargin = (int)(4 * dp) };
        AddView(_thumb, thumbParams);

        _bubble = new TextView(context) { Visibility = ViewStates.Gone, TextSize = 15 };
        _bubble.SetTextColor(Color.White);
        _bubble.SetTypeface(_bubble.Typeface, Android.Graphics.TypefaceStyle.Bold);
        _bubble.SetPadding((int)(14 * dp), (int)(8 * dp), (int)(14 * dp), (int)(8 * dp));
        var bubbleShape = new GradientDrawable();
        bubbleShape.SetCornerRadius(18 * dp);
        bubbleShape.SetColor(Theme.Brand.Light.ToPlatform());
        _bubble.Background = bubbleShape;
        AddView(_bubble, new LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent, GravityFlags.Top | GravityFlags.End) { RightMargin = (int)(24 * dp) });

        _hide = new Java.Lang.Runnable(() =>
        {
            if (!_dragging)
                _thumb.Animate()?.Alpha(0).SetDuration(250).Start();
        });
        list.AddOnScrollListener(new Follow(this));
    }

    private bool Long => _adapter.ItemCount > MinRows;

    private float Travel => Math.Max(1, Height - _thumbHeight);

    /// <summary>Puts the handle where the grid is, shows it and hides it again after a pause.</summary>
    private void OnListScrolled()
    {
        if (_dragging || !Long)
            return;
        var range = _list.ComputeVerticalScrollRange() - _list.ComputeVerticalScrollExtent();
        if (range <= 0)
            return;
        _thumb.TranslationY = Travel * _list.ComputeVerticalScrollOffset() / range;
        _thumb.Alpha = 1;
        RemoveCallbacks(_hide);
        PostDelayed(_hide, 1500);
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null)
            return false;
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                // Only a finger on the visible handle (with some room around it) drags; anything else goes to the grid.
                if (!Long || _thumb.Alpha < 0.5f || e.GetX() < Width - _touchWidth
                    || e.GetY() < _thumb.TranslationY - _thumbHeight / 2f || e.GetY() > _thumb.TranslationY + _thumbHeight * 1.5f)
                    return false;
                _dragging = true;
                RemoveCallbacks(_hide);
                Parent?.RequestDisallowInterceptTouchEvent(true);
                _list.StopScroll();
                DragTo(e.GetY());
                return true;
            case MotionEventActions.Move when _dragging:
                DragTo(e.GetY());
                return true;
            case MotionEventActions.Up or MotionEventActions.Cancel when _dragging:
                _dragging = false;
                _bubble.Visibility = ViewStates.Gone;
                PostDelayed(_hide, 1500);
                return true;
        }
        return _dragging;
    }

    private void DragTo(float y)
    {
        var top = Math.Clamp(y - _thumbHeight / 2f, 0, Travel);
        _thumb.TranslationY = top;
        var position = (int)(top / Travel * (_adapter.ItemCount - 1));
        _layout.ScrollToPositionWithOffset(position, 0);
        if (_adapter.MonthAt(position) is { } month)
        {
            _bubble.Text = month;
            _bubble.Visibility = ViewStates.Visible;
            _bubble.TranslationY = Math.Max(0, top + _thumbHeight / 2f - _bubble.Height / 2f);
        }
    }

    private sealed class Follow(Scrubber owner) : RecyclerView.OnScrollListener
    {
        public override void OnScrolled(RecyclerView recyclerView, int dx, int dy) => owner.OnListScrolled();
    }
}
