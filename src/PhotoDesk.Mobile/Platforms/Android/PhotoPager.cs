using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using AndroidX.RecyclerView.Widget;
using Bumptech.Glide;
using Bumptech.Glide.Load.Engine;
using Bumptech.Glide.Load.Model;
using Bumptech.Glide.Request;
using Microsoft.Maui.Handlers;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using AView = Android.Views.View;
using Color = Android.Graphics.Color;
using Matrix = Android.Graphics.Matrix;
using RectF = Android.Graphics.RectF;

namespace PhotoDesk.Mobile;

/// <summary>
/// Photos full screen, one page per photo, drawn by Android itself: a RecyclerView that snaps page by page, the
/// pictures loaded by Glide (the thumbnail at once, then the preview at full size). Two fingers or a double tap zoom
/// in; while zoomed a finger moves the photo, and at its edge the swipe goes on to the next photo.
/// </summary>
public sealed class PhotoPager : Microsoft.Maui.Controls.View
{
    public IReadOnlyList<LibraryAsset> Assets { get; private set; } = [];
    public int Position { get; private set; }
    public bool FillPhotos { get; set; }
    public event Action? PhotoOpened;
    internal void OpenPhoto() => PhotoOpened?.Invoke();

    /// <summary>Another photo came to rest on screen (its index in <see cref="Assets"/>).</summary>
    public event Action<int>? PositionChanged;
    /// <summary>A single tap on the photo (shows or hides the bars).</summary>
    public event Action? Tapped;
    /// <summary>The play button of a video was tapped.</summary>
    public event Action<int>? PlayTapped;
    /// <summary>A vertical swipe on a photo that is not zoomed: 1 up, -1 down.</summary>
    public event Action<int>? Swiped;

    /// <summary>Moves to another photo without the swipe (a tap on the thumbnail strip).</summary>
    public void ScrollTo(int position)
    {
        if (position < 0 || position >= Assets.Count)
            return;
        (Handler as PhotoPagerHandler)?.ScrollTo(position);
        OnPositionChanged(position);
    }

    public void Show(IReadOnlyList<LibraryAsset> assets, int position)
    {
        Assets = assets;
        Position = Math.Clamp(position, 0, Math.Max(0, assets.Count - 1));
        (Handler as PhotoPagerHandler)?.Reload();
    }

    internal void OnPositionChanged(int position)
    {
        if (position == Position)
            return;
        Position = position;
        PositionChanged?.Invoke(position);
    }

    internal void OnTapped() => Tapped?.Invoke();
    internal void OnPlayTapped(int position) => PlayTapped?.Invoke(position);
    internal void OnSwiped(int direction) => Swiped?.Invoke(direction);
}

public sealed class PhotoPagerHandler() : ViewHandler<PhotoPager, RecyclerView>(PropertyMapper)
{
    private static readonly IPropertyMapper<PhotoPager, PhotoPagerHandler> PropertyMapper = new PropertyMapper<PhotoPager, PhotoPagerHandler>(ViewMapper);
    private PagerAdapter? _adapter;
    private LinearLayoutManager? _layout;

    protected override RecyclerView CreatePlatformView()
    {
        var view = new RecyclerView(Context);
        _layout = new LinearLayoutManager(Context, LinearLayoutManager.Horizontal, false);
        _adapter = new PagerAdapter(Context, () => VirtualView?.OpenPhoto(), () => VirtualView?.OnTapped(), i => VirtualView?.OnPlayTapped(i), d => VirtualView?.OnSwiped(d));
        view.SetLayoutManager(_layout);
        view.SetAdapter(_adapter);
        view.SetBackgroundColor(Color.Black);
        view.HasFixedSize = true;
        var snap = new PagerSnapHelper();
        snap.AttachToRecyclerView(view);
        view.AddOnScrollListener(new SettleListener(snap, _layout, p => VirtualView?.OnPositionChanged(p)));
        return view;
    }

    protected override void ConnectHandler(RecyclerView platformView)
    {
        base.ConnectHandler(platformView);
        Reload();
    }

    public void ScrollTo(int position) => _layout?.ScrollToPosition(position);

    public void Reload()
    {
        if (_adapter is null || VirtualView is null)
            return;
        _adapter.SetAssets(VirtualView.Assets, VirtualView.FillPhotos);
        _layout?.ScrollToPosition(VirtualView.Position);
    }

    private sealed class SettleListener(PagerSnapHelper snap, LinearLayoutManager layout, Action<int> settled) : RecyclerView.OnScrollListener
    {
        public override void OnScrollStateChanged(RecyclerView recyclerView, int newState)
        {
            if (newState != RecyclerView.ScrollStateIdle || snap.FindSnapView(layout) is not { } page)
                return;
            var position = layout.GetPosition(page);
            if (position >= 0)
                settled(position);
        }
    }
}

internal sealed class PagerAdapter(Context context, Action openPhoto, Action tapped, Action<int> playTapped, Action<int> swiped) : RecyclerView.Adapter
{
    private IReadOnlyList<LibraryAsset> _assets = [];
    private bool _fillPhotos;

    public void SetAssets(IReadOnlyList<LibraryAsset> assets, bool fillPhotos)
    {
        _assets = assets;
        _fillPhotos = fillPhotos;
        NotifyDataSetChanged();
    }

    public override int ItemCount => _assets.Count;

    public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
    {
        var page = new FrameLayout(context) { LayoutParameters = new RecyclerView.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent) };
        var image = new ZoomImageView(context);
        page.AddView(image, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        var size = (int)(72 * context.Resources!.DisplayMetrics!.Density);
        var play = new ImageView(context);
        play.SetImageResource(Resource.Drawable.ic_play_w);
        var pad = size / 4;
        play.SetPadding(pad, pad, pad, pad);
        var round = new Android.Graphics.Drawables.GradientDrawable();
        round.SetShape(Android.Graphics.Drawables.ShapeType.Oval);
        round.SetColor(Color.Argb(0x88, 0, 0, 0));
        play.Background = round;
        page.AddView(play, new FrameLayout.LayoutParams(size, size, GravityFlags.Center));
        var holder = new PageHolder(page, image, play);
        image.OpenPhoto += openPhoto;
        image.Tapped += tapped;
        image.Swiped += swiped;
        play.Click += (_, _) =>
        {
            if (holder.BindingAdapterPosition >= 0)
                playTapped(holder.BindingAdapterPosition);
        };
        return holder;
    }

    public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
    {
        var h = (PageHolder)holder;
        var asset = _assets[position];
        h.Play.Visibility = asset.IsVideo ? ViewStates.Visible : ViewStates.Gone;
        h.Image.ResetZoom(_fillPhotos && !asset.IsVideo);
        Glide.With(context).Clear(h.Image);
        h.Image.SetImageDrawable(null);
        _ = LoadPhotoAsync(h, asset.Id, ++h.Generation);
    }

    private async Task LoadPhotoAsync(PageHolder holder, string id, int generation)
    {
        try
        {
            foreach (var kind in new[] { MediaKind.Thumbnail, MediaKind.Preview })
            {
                var path = await Phone.Media.GetFileAsync(id, kind);
                if (generation != holder.Generation || holder.Image.Handle == IntPtr.Zero) return;
                if (path is null) continue;
                Glide.With(context).Load(new Java.IO.File(path))
                    .Apply(new RequestOptions().DontTransform().Override(int.MinValue).SetDiskCacheStrategy(DiskCacheStrategy.None!))
                    .Into(holder.Image);
            }
        }
        catch (Exception) { /* Keep the last available image. */ }
    }

    private sealed class PageHolder(AView page, ZoomImageView image, ImageView play) : RecyclerView.ViewHolder(page)
    {
        public int Generation;
        public ZoomImageView Image { get; } = image;
        public ImageView Play { get; } = play;
    }
}

/// <summary>
/// A photo that fits the screen and zooms: pinch (up to 5×), double tap (2.5× where tapped, again to fit), and while
/// zoomed one finger moves it. The page swipe is held back while zoomed, except when the photo is at its edge.
/// </summary>
internal sealed class ZoomImageView : ImageView
{
    private const float MaxScale = 5f;
    private readonly Matrix _fit = new();
    private readonly Matrix _zoom = new();
    private readonly Matrix _shown = new();
    private readonly ScaleGestureDetector _pinch;
    private readonly GestureDetector _gestures;
    private float _scale = 1f;
    private bool _atEdge;
    private bool _fill;
    private float _minimum = 1f;
    public event Action? OpenPhoto;

    public event Action? Tapped;

    /// <summary>A quick vertical swipe while not zoomed: 1 up, -1 down.</summary>
    public event Action<int>? Swiped;

    public ZoomImageView(Context context) : base(context)
    {
        SetScaleType(ScaleType.Matrix!);
        _pinch = new ScaleGestureDetector(context, new PinchListener(this)) { QuickScaleEnabled = false };
        var taps = new TapListener(this);
        _gestures = new GestureDetector(context, taps);
        _gestures.SetOnDoubleTapListener(taps);
    }

    private bool IsZoomed => _scale > 1.01f;

    public override void SetImageDrawable(Android.Graphics.Drawables.Drawable? drawable)
    {
        base.SetImageDrawable(drawable);
        // The thumbnail is replaced by the preview: keep the zoom, only the picture's size changes.
        Fit();
    }

    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        Fit();
    }

    public void ResetZoom(bool fill)
    {
        _fill = fill;
        _zoom.Reset();
        _scale = 1f;
        Fit();
    }

    private void Fit()
    {
        _fit.Reset();
        if (Drawable is { IntrinsicWidth: > 0, IntrinsicHeight: > 0 } d && Width > 0 && Height > 0)
        {
            var x = (float)Width / d.IntrinsicWidth;
            var y = (float)Height / d.IntrinsicHeight;
            var s = _fill ? Math.Max(x, y) : Math.Min(x, y);
            // A year preview starts cropped, but pinching inward must reveal the full frame.
            _minimum = Math.Min(x, y) / s;
            _fit.SetScale(s, s);
            _fit.PostTranslate((Width - d.IntrinsicWidth * s) / 2, (Height - d.IntrinsicHeight * s) / 2);
        }
        Apply();
    }

    /// <summary>Keeps the photo on screen: centred when smaller than the screen, its edges at the screen's otherwise.</summary>
    private void Apply()
    {
        if (Drawable is { IntrinsicWidth: > 0, IntrinsicHeight: > 0 } d)
        {
            _shown.Set(_fit);
            _shown.PostConcat(_zoom);
            var r = new RectF(0, 0, d.IntrinsicWidth, d.IntrinsicHeight);
            _shown.MapRect(r);
            float dx = r.Width() <= Width ? (Width - r.Width()) / 2 - r.Left : r.Left > 0 ? -r.Left : r.Right < Width ? Width - r.Right : 0;
            float dy = r.Height() <= Height ? (Height - r.Height()) / 2 - r.Top : r.Top > 0 ? -r.Top : r.Bottom < Height ? Height - r.Bottom : 0;
            _zoom.PostTranslate(dx, dy);
        }
        _shown.Set(_fit);
        _shown.PostConcat(_zoom);
        ImageMatrix = _shown;
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e is null)
            return false;
        if (e.ActionMasked == MotionEventActions.Down)
            _atEdge = false;
        _pinch.OnTouchEvent(e);
        _gestures.OnTouchEvent(e);
        Parent?.RequestDisallowInterceptTouchEvent(e.PointerCount > 1 || (IsZoomed && !_atEdge));
        return true;
    }

    private void ScaleBy(float factor, float x, float y)
    {
        var target = Math.Clamp(_scale * factor, _minimum, MaxScale);
        var f = target / _scale;
        _zoom.PostScale(f, f, x, y);
        _scale = target;
        Apply();
    }

    private sealed class PinchListener(ZoomImageView view) : ScaleGestureDetector.SimpleOnScaleGestureListener
    {
        public override bool OnScaleBegin(ScaleGestureDetector detector) => true;

        public override bool OnScale(ScaleGestureDetector detector)
        {
            view.ScaleBy(detector.ScaleFactor, detector.FocusX, detector.FocusY);
            return true;
        }
    }

    private sealed class TapListener(ZoomImageView view) : GestureDetector.SimpleOnGestureListener
    {
        public override bool OnDown(MotionEvent e) => true;

        public override bool OnSingleTapConfirmed(MotionEvent e)
        {
            view.Tapped?.Invoke();
            return true;
        }

        public override bool OnDoubleTap(MotionEvent e)
        {
            if (view._fill)
                view.OpenPhoto?.Invoke();
            else if (view.IsZoomed)
                view.ResetZoom(view._fill);
            else
                view.ScaleBy(2.5f, e.GetX(), e.GetY());
            return true;
        }

        public override bool OnFling(MotionEvent? e1, MotionEvent e2, float velocityX, float velocityY)
        {
            if (view.IsZoomed || e1 is null || e1.PointerCount > 1 || e2.PointerCount > 1)
                return false;
            var dx = e2.GetX() - e1.GetX();
            var dy = e2.GetY() - e1.GetY();
            var far = 72 * (view.Resources?.DisplayMetrics?.Density ?? 2);
            if (Math.Abs(dy) < far || Math.Abs(dy) < Math.Abs(dx) * 1.5f || Math.Abs(velocityY) < 600)
                return false;
            view.Swiped?.Invoke(dy > 0 ? -1 : 1);
            return true;
        }

        public override bool OnScroll(MotionEvent? e1, MotionEvent e2, float distanceX, float distanceY)
        {
            if (!view.IsZoomed)
                return false;
            var before = new float[9];
            view._zoom.GetValues(before);
            view._zoom.PostTranslate(-distanceX, -distanceY);
            view.Apply();
            var after = new float[9];
            view._zoom.GetValues(after);
            // Nothing moved sideways: the photo is at its edge, so the swipe goes to the page.
            view._atEdge = Math.Abs(distanceX) > Math.Abs(distanceY) && Math.Abs(after[Matrix.MtransX] - before[Matrix.MtransX]) < 0.5f;
            return true;
        }
    }
}
