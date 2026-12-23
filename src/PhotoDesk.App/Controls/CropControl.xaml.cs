using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PhotoDesk.Core.Editing;
using Windows.Foundation;

namespace PhotoDesk.Controls;

/// <summary>
/// Crop rectangle editor: drag the corners to resize, drag inside to move, drag outside to draw a new one.
/// The selection is kept in normalized image coordinates, optionally locked to an aspect ratio.
/// </summary>
public sealed partial class CropControl : UserControl
{
    private const double HandleHitRadius = 22;
    private const double MinSize = 0.03;

    private int _pixelWidth = 1;
    private int _pixelHeight = 1;
    private Rect _image;          // where the image is drawn, in Surface coordinates
    private NormRect _selection = NormRect.Full;
    private double? _aspect;      // width / height in pixels; null = free

    private enum DragMode { None, Move, Corner, Draw }
    private DragMode _mode;
    private int _corner;          // 0 = top-left, 1 = top-right, 2 = bottom-right, 3 = bottom-left
    private Point _dragStart;     // normalized
    private NormRect _startSelection;

    public CropControl()
    {
        InitializeComponent();
    }

    public NormRect Selection
    {
        get => _selection;
        set
        {
            _selection = value.Normalized();
            Render();
        }
    }

    public void SetImage(ImageSource source, int pixelWidth, int pixelHeight)
    {
        Img.Source = source;
        _pixelWidth = Math.Max(1, pixelWidth);
        _pixelHeight = Math.Max(1, pixelHeight);
        Layout();
    }

    /// <summary>Locks the selection to <paramref name="aspect"/> (width / height, in pixels) and fits it inside the current one.</summary>
    public void SetAspect(double? aspect)
    {
        _aspect = aspect;
        if (aspect is not { } a)
            return;
        var s = _selection;
        // Normalized width/height ratio that corresponds to the pixel aspect.
        var normAspect = a * _pixelHeight / _pixelWidth;
        var w = s.Width;
        var h = w / normAspect;
        if (h > s.Height)
        {
            h = s.Height;
            w = h * normAspect;
        }
        var cx = (s.X1 + s.X2) / 2;
        var cy = (s.Y1 + s.Y2) / 2;
        Selection = Fit(new NormRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2));
    }

    // ---- Layout & drawing ----

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => Layout();

    private void Layout()
    {
        var w = Root.ActualWidth - Root.Padding.Left - Root.Padding.Right;
        var h = Root.ActualHeight - Root.Padding.Top - Root.Padding.Bottom;
        if (w <= 0 || h <= 0)
            return;
        var scale = Math.Min(w / _pixelWidth, h / _pixelHeight);
        var dw = _pixelWidth * scale;
        var dh = _pixelHeight * scale;
        _image = new Rect((w - dw) / 2, (h - dh) / 2, dw, dh);

        Img.Width = dw;
        Img.Height = dh;
        Canvas.SetLeft(Img, _image.X);
        Canvas.SetTop(Img, _image.Y);
        OuterRect.Rect = _image;
        Render();
    }

    private void Render()
    {
        if (_image.Width <= 0)
            return;
        var r = ToScreen(_selection);
        InnerRect.Rect = r;
        Frame.Width = r.Width;
        Frame.Height = r.Height;
        Canvas.SetLeft(Frame, r.X);
        Canvas.SetTop(Frame, r.Y);

        SetLine(ThirdV1, r.X + r.Width / 3, r.Y, r.X + r.Width / 3, r.Y + r.Height);
        SetLine(ThirdV2, r.X + r.Width * 2 / 3, r.Y, r.X + r.Width * 2 / 3, r.Y + r.Height);
        SetLine(ThirdH1, r.X, r.Y + r.Height / 3, r.X + r.Width, r.Y + r.Height / 3);
        SetLine(ThirdH2, r.X, r.Y + r.Height * 2 / 3, r.X + r.Width, r.Y + r.Height * 2 / 3);

        var corners = Corners(r);
        var handles = new[] { Handle0, Handle1, Handle2, Handle3 };
        for (var i = 0; i < 4; i++)
        {
            Canvas.SetLeft(handles[i], corners[i].X - handles[i].Width / 2);
            Canvas.SetTop(handles[i], corners[i].Y - handles[i].Height / 2);
        }
    }

    private static void SetLine(Line line, double x1, double y1, double x2, double y2)
    {
        line.X1 = x1; line.Y1 = y1; line.X2 = x2; line.Y2 = y2;
    }

    private static Point[] Corners(Rect r) =>
        [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];

    private Rect ToScreen(NormRect n) => new(
        _image.X + n.X1 * _image.Width, _image.Y + n.Y1 * _image.Height,
        Math.Max(0, n.Width * _image.Width), Math.Max(0, n.Height * _image.Height));

    private Point ToNormalized(Point p) => new(
        Math.Clamp((p.X - _image.X) / _image.Width, 0, 1), Math.Clamp((p.Y - _image.Y) / _image.Height, 0, 1));

    // ---- Interaction ----

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var screen = e.GetCurrentPoint(Surface).Position;
        var r = ToScreen(_selection);
        var corners = Corners(r);
        _corner = Array.FindIndex(corners, c => Distance(c, screen) <= HandleHitRadius);
        _mode = _corner >= 0 ? DragMode.Corner : r.Contains(screen) ? DragMode.Move : DragMode.Draw;
        _dragStart = ToNormalized(screen);
        _startSelection = _selection;
        if (_mode == DragMode.Draw)
        {
            // Start a new rectangle at the pointer; it grows from the opposite (fixed) corner.
            _startSelection = new NormRect(_dragStart.X, _dragStart.Y, _dragStart.X, _dragStart.Y);
            _corner = 2;
            _mode = DragMode.Corner;
        }
        Root.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_mode == DragMode.None)
            return;
        var p = ToNormalized(e.GetCurrentPoint(Surface).Position);
        var s = _startSelection;

        if (_mode == DragMode.Move)
        {
            var dx = Math.Clamp(p.X - _dragStart.X, -s.X1, 1 - s.X2);
            var dy = Math.Clamp(p.Y - _dragStart.Y, -s.Y1, 1 - s.Y2);
            Selection = new NormRect(s.X1 + dx, s.Y1 + dy, s.X2 + dx, s.Y2 + dy);
            return;
        }

        // Corner drag: the opposite corner stays where it was.
        var (fx, fy) = _corner switch
        {
            0 => (s.X2, s.Y2),
            1 => (s.X1, s.Y2),
            2 => (s.X1, s.Y1),
            _ => (s.X2, s.Y1),
        };
        var w = Math.Max(MinSize, Math.Abs(p.X - fx));
        var h = Math.Max(MinSize, Math.Abs(p.Y - fy));
        if (_aspect is { } a)
        {
            var normAspect = a * _pixelHeight / _pixelWidth;
            if (w / h > normAspect) w = h * normAspect;
            else h = w / normAspect;
        }
        var signX = p.X >= fx ? 1 : -1;
        var signY = p.Y >= fy ? 1 : -1;
        // Keep inside the image (shrinking both sides to preserve the aspect).
        var maxW = signX > 0 ? 1 - fx : fx;
        var maxH = signY > 0 ? 1 - fy : fy;
        var k = Math.Min(1, Math.Min(maxW / w, maxH / h));
        w *= k;
        h *= k;
        Selection = new NormRect(fx, fy, fx + signX * w, fy + signY * h);
    }

    private void Root_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _mode = DragMode.None;
        Root.ReleasePointerCapture(e.Pointer);
    }

    private void Root_PointerCaptureLost(object sender, PointerRoutedEventArgs e) => _mode = DragMode.None;

    private static NormRect Fit(NormRect r)
    {
        var dx = r.X1 < 0 ? -r.X1 : r.X2 > 1 ? 1 - r.X2 : 0;
        var dy = r.Y1 < 0 ? -r.Y1 : r.Y2 > 1 ? 1 - r.Y2 : 0;
        return new NormRect(r.X1 + dx, r.Y1 + dy, r.X2 + dx, r.Y2 + dy);
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
