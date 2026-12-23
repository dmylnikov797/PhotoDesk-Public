using System.Globalization;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using Windows.Storage.Pickers;
using Windows.UI;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// "On this day" as photos on a desk: prints of past years lying in a heap, a little turned and overlapping.
/// They can be moved with the mouse, opened, and chosen with the round check to make one picture to send —
/// laid out like on the desk or as an even collage.
/// </summary>
public sealed partial class DeskPage : Page, IBackHandler
{
    private const int MaxPicture = 12;
    private static readonly CultureInfo Russian = PhotoDesk.Core.Lang.Culture;
    private static readonly (int Width, int Height)[] Sizes = [(1080, 1080), (1080, 1920)];

    /// <summary>A print on the desk; its place is kept as shares of the desk, so it survives a resize.</summary>
    private sealed class Print(string id, int year)
    {
        public string Id { get; } = id;
        public int Year { get; } = year;
        public ImageSource? Image { get; set; }
        public double Aspect { get; set; } = 4 / 3.0;   // width / height
        public double Cx { get; set; }
        public double Cy { get; set; }
        public double Angle { get; set; }
        public Grid? View { get; set; }
        public Grid? Check { get; set; }
    }

    private List<(int Year, IReadOnlyList<string> Ids)> _years = [];
    private int? _year;                                        // null: all years
    private List<string> _ids = [];
    private readonly Dictionary<string, int> _yearOf = [];
    private readonly List<Print> _prints = [];
    private readonly List<string> _selected = [];              // in the order they were chosen
    private readonly Dictionary<string, BitmapImage> _big = [];
    private readonly Random _random = new();
    private bool _selecting;
    private bool _scattered;      // the prints get their places once the desk has a size
    private (int Cols, int Rows) _grid = (1, 1);
    private int _version;
    private int _z;
    private int _pictureSeed = Environment.TickCount;

    // Dragging
    private Print? _dragged;
    private Windows.Foundation.Point _dragStart;
    private double _dragLeft, _dragTop;
    private bool _moved;
    private bool _overFolder;

    // Double click opens a print (a single one only lifts it, so a slip of the mouse doesn't leave the desk)
    private string? _clickedId;
    private long _clickedAt;

    private static readonly List<string> DemoHidden = [];

    /// <summary>Photos put into the red folder; kept in the settings (in the demo only in memory).</summary>
    private static List<string> Hidden => Core.Demo.DemoMode.IsOn ? DemoHidden : AppServices.Settings.Current.DeskHidden;

    public DeskPage()
    {
        InitializeComponent();
        Folder.Shadow = new ThemeShadow();
        Folder.Translation = new Vector3(0, 0, 40);
        ActualThemeChanged += (_, _) => PaintDesk();
        PaintDesk();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        // Back from the viewer: the desk stays as it was left.
        if (e.NavigationMode == NavigationMode.Back && _years.Count > 0)
            return;
        if (e.Parameter is not DeskArgs args)
            return;

        _years = args.Years.Where(y => y.Ids.Count > 0).OrderByDescending(y => y.Year).ToList();
        _yearOf.Clear();
        foreach (var (year, ids) in _years)
            foreach (var id in ids)
                _yearOf.TryAdd(id, year);
        _selected.Clear();
        _big.Clear();
        SetSelecting(false);
        Composer.Visibility = Visibility.Collapsed;
        TitleText.Text = T("В этот день · ") + DateTime.Now.ToString("d MMMM", Russian);
        BuildYearButtons(args.Year);
        await ShowAsync(_years.Any(y => y.Year == args.Year) ? args.Year : null);
        if (args.ShowPicture)
        {
            _selected.AddRange(_years.Select(y => y.Ids[0]).Take(4));
            await OpenPictureAsync();
        }
    }

    public bool TryGoBack()
    {
        if (Composer.Visibility == Visibility.Visible)
        {
            Composer.Visibility = Visibility.Collapsed;
            return true;
        }
        if (_selecting)
        {
            SetSelecting(false);
            return true;
        }
        return false;
    }

    // ---- Years ----

    private void BuildYearButtons(int chosen)
    {
        YearsPanel.Children.Clear();
        var now = DateTime.Now.Year;
        var buttons = _years.Select(y => (Year: (int?)y.Year, Label: F("{0} назад", Ru.Years(now - y.Year)), Tip: $"{y.Year} · {Ru.Photos(y.Ids.Count)}")).ToList();
        if (_years.Count > 1)
            buttons.Add((null, T("Все годы"), Ru.Photos(_years.Sum(y => y.Ids.Count))));
        foreach (var (year, label, tip) in buttons)
        {
            var button = new ToggleButton { Content = label, Tag = year, IsChecked = year == chosen, CornerRadius = new CornerRadius(14) };
            ToolTipService.SetToolTip(button, tip);
            button.Click += async (_, _) => await ShowAsync(year);
            YearsPanel.Children.Add(button);
        }
        YearsPanel.Visibility = buttons.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ShowAsync(int? year)
    {
        _year = year;
        foreach (var button in YearsPanel.Children.OfType<ToggleButton>())
            button.IsChecked = (int?)button.Tag == year;
        _ids = _years.Where(y => year is null || y.Year == year).SelectMany(y => y.Ids).Distinct().Where(id => !Hidden.Contains(id)).ToList();
        UpdateFolder();
        await LayDeskAsync();
    }

    // ---- The desk ----

    private void PaintDesk()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        DeskArea.Background = new SolidColorBrush(dark ? Color.FromArgb(255, 0x3B, 0x32, 0x29) : Color.FromArgb(255, 0xE6, 0xD8, 0xC3));
        EmptyText.Foreground = new SolidColorBrush(dark ? Color.FromArgb(0xCC, 0xF2, 0xEA, 0xDE) : Color.FromArgb(0xCC, 0x3A, 0x2E, 0x1E));
    }

    private async Task LayDeskAsync()
    {
        var version = ++_version;
        Table.Children.Clear();
        _prints.Clear();
        EmptyText.Visibility = _ids.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _yearOf.Keys.Any(Hidden.Contains)
            ? T("Все фото убраны в красную папку. Щёлкните по ней, чтобы вернуть их на стол.")
            : T("Фото этого дня не нашлось.");
        if (_ids.Count == 0)
            return;

        Busy.IsActive = true;
        // All the photos of the day lie on the desk at once; a crowded desk gets smaller pictures.
        var batch = _ids.Select(id => new Print(id, _yearOf.GetValueOrDefault(id))).ToList();
        var decode = batch.Count > 30 ? 400 : 640;
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(batch.Select(async p =>
        {
            await gate.WaitAsync();
            try
            {
                var image = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(p.Id, MediaKind.Preview), decode);
                p.Image = image;
                if (image is { PixelWidth: > 0, PixelHeight: > 0 })
                    p.Aspect = image.PixelWidth / (double)image.PixelHeight;
            }
            finally
            {
                gate.Release();
            }
        }));
        if (version != _version)
            return;
        Busy.IsActive = false;

        _prints.AddRange(batch);
        _scattered = false;
        foreach (var print in _prints)
            Table.Children.Add(MakeDeskPrint(print));
        Arrange();
    }

    /// <summary>A loose grid with a little jitter and turn: a heap that still lets every photo show.</summary>
    private static (int Cols, int Rows) Scatter(List<Print> prints, double aspect, Random random)
    {
        var n = prints.Count;
        if (n == 0)
            return (1, 1);
        var cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(n * Math.Max(0.3, aspect))), 1, n);
        var rows = (int)Math.Ceiling(n / (double)cols);
        var order = prints.OrderBy(_ => random.Next()).ToList();
        for (var i = 0; i < n; i++)
        {
            int c = i % cols, r = i / cols;
            var inRow = Math.Min(cols, n - r * cols);
            order[i].Cx = (c + 0.5 + (cols - inRow) / 2.0 + (random.NextDouble() - 0.5) * 0.5) / cols;
            order[i].Cy = (r + 0.5 + (random.NextDouble() - 0.5) * 0.5) / rows;
            order[i].Angle = (random.NextDouble() - 0.5) * (n == 1 ? 6 : 16);
        }
        // Who lies on top is random too.
        var shuffled = prints.OrderBy(_ => random.Next()).ToList();
        prints.Clear();
        prints.AddRange(shuffled);
        return (cols, rows);
    }

    /// <summary>Photo size for a cell of the loose grid; above 1, <paramref name="scale"/> lets prints overlap.</summary>
    private static (double W, double H) PhotoSize(Print print, double cellWidth, double cellHeight, double scale)
    {
        // The white frame takes about a tenth of the width and a fifth of the height.
        double w = cellWidth * scale * 0.9, h = cellHeight * scale * 0.8;
        return print.Aspect > w / h ? (w, w / print.Aspect) : (h * print.Aspect, h);
    }

    private Grid MakeDeskPrint(Print print)
    {
        var view = MakePrint(print, liveShadow: true);
        var check = new Grid
        {
            Width = 28, Height = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        view.Children.Add(check);
        print.View = view;
        print.Check = check;
        UpdateCheck(print);

        view.PointerPressed += (_, e) => Press(print, e);
        view.PointerMoved += (_, e) => Move(e);
        view.PointerReleased += (_, e) => Release(print, e);
        view.PointerCaptureLost += (_, _) => EndDrag();
        view.RightTapped += (_, e) => PhotoClipboard.ShowMenu(view, e.GetPosition(view), print.Id, false);
        return view;
    }

    /// <summary>A white print with a photo and the year written below; laid out by <see cref="SizePrint"/>.</summary>
    private static Grid MakePrint(Print print, bool liveShadow)
    {
        var frame = new Border
        {
            Background = new SolidColorBrush(Colors.White),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = new Grid
            {
                Children =
                {
                    new Image { Source = print.Image, Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top },
                    new TextBlock
                    {
                        Text = print.Year > 0 ? print.Year.ToString(CultureInfo.InvariantCulture) : "",
                        FontFamily = new FontFamily("Segoe Print"),
                        Foreground = new SolidColorBrush(Color.FromArgb(255, 0x6B, 0x4A, 0x2A)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                    },
                },
            },
        };
        if (liveShadow)
        {
            frame.Shadow = new ThemeShadow();
            frame.Translation = new Vector3(0, 0, 16);
        }
        var view = new Grid { RenderTransform = new CompositeTransform { Rotation = print.Angle } };
        view.Children.Add(frame);
        return view;
    }

    /// <summary>Sets the sizes inside a print for a photo of <paramref name="w"/> × <paramref name="h"/>; returns the print size.</summary>
    private static (double W, double H) SizePrint(Grid view, double w, double h)
    {
        var frame = (Border)view.Children[0];
        var inner = (Grid)frame.Child;
        var image = (Image)inner.Children[0];
        var year = (TextBlock)inner.Children[1];
        var pad = Math.Max(6, Math.Min(w, h) * 0.05);
        var bottom = pad * 3.4;
        image.Width = w;
        image.Height = h;
        frame.Padding = new Thickness(pad, pad, pad, 0);
        year.FontSize = Math.Max(11, bottom * 0.42);
        year.Margin = new Thickness(0, 0, 0, bottom * 0.12);
        inner.Height = h + bottom;
        double fw = w + pad * 2 + 2, fh = h + bottom + pad + 2;
        view.Width = fw;
        view.Height = fh;
        if (view.RenderTransform is CompositeTransform t)
        {
            t.CenterX = fw / 2;
            t.CenterY = fh / 2;
        }
        if (view.Children.Count > 1 && view.Children[1] is Grid check)
            check.Margin = new Thickness(0, pad + 8, pad + 8, 0);
        return (fw, fh);
    }

    private void Arrange()
    {
        double width = DeskArea.ActualWidth, height = DeskArea.ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        if (!_scattered)
        {
            _grid = Scatter(_prints, width / height, _random);
            _scattered = true;
            Table.Children.Clear();
            foreach (var print in _prints)
                if (print.View is { } v)
                {
                    Canvas.SetZIndex(v, 0);
                    if (v.RenderTransform is CompositeTransform t)
                        t.Rotation = print.Angle;
                    Table.Children.Add(v);
                }
        }
        Table.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width, height) };
        // The more photos, the smaller the cells: let them overlap more so each stays big enough to make out.
        var scale = 1.12 + Math.Clamp((_prints.Count - 15) / 60.0, 0, 0.4);
        foreach (var print in _prints)
        {
            if (print.View is not { } view)
                continue;
            var (w, h) = PhotoSize(print, width / _grid.Cols, height / _grid.Rows, scale);
            var (fw, fh) = SizePrint(view, w, h);
            Canvas.SetLeft(view, Math.Clamp(print.Cx * width - fw / 2, 4, Math.Max(4, width - fw - 4)));
            Canvas.SetTop(view, Math.Clamp(print.Cy * height - fh / 2, 4, Math.Max(4, height - fh - 4)));
        }
    }

    private void DeskArea_SizeChanged(object sender, SizeChangedEventArgs e) => Arrange();

    private async void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_prints.Count == 0)
        {
            await LayDeskAsync();
            return;
        }
        _scattered = false;
        Arrange();
    }

    // ---- Moving prints with the mouse; a click without moving opens (or, while choosing, marks) the photo ----

    private void Press(Print print, PointerRoutedEventArgs e)
    {
        if (print.View is not { } view || !e.GetCurrentPoint(view).Properties.IsLeftButtonPressed)
            return;
        _dragged = print;
        _dragStart = e.GetCurrentPoint(Table).Position;
        _dragLeft = Canvas.GetLeft(view);
        _dragTop = Canvas.GetTop(view);
        _moved = false;
        Canvas.SetZIndex(view, ++_z);
        view.CapturePointer(e.Pointer);
        if (view.RenderTransform is CompositeTransform t)
            t.ScaleX = t.ScaleY = 1.03;
        e.Handled = true;
    }

    private void Move(PointerRoutedEventArgs e)
    {
        if (_dragged?.View is not { } view)
            return;
        var at = e.GetCurrentPoint(Table).Position;
        double dx = at.X - _dragStart.X, dy = at.Y - _dragStart.Y;
        if (!_moved && Math.Abs(dx) + Math.Abs(dy) < 5)
            return;
        _moved = true;
        // Keep a good part of the print on the desk.
        Canvas.SetLeft(view, Math.Clamp(_dragLeft + dx, -view.Width * 0.5, Table.ActualWidth - view.Width * 0.5));
        Canvas.SetTop(view, Math.Clamp(_dragTop + dy, -view.Height * 0.5, Table.ActualHeight - view.Height * 0.5));
        SetOverFolder(IsOverFolder(at));
        e.Handled = true;
    }

    private void Release(Print print, PointerRoutedEventArgs e)
    {
        if (_dragged != print || print.View is not { } view)
            return;
        var moved = _moved;
        var intoFolder = moved && IsOverFolder(e.GetCurrentPoint(Table).Position);
        view.ReleasePointerCapture(e.Pointer);
        EndDrag();
        e.Handled = true;
        if (intoFolder)
            _ = HideAsync(print);
        else if (moved)
        {
            print.Cx = (Canvas.GetLeft(view) + view.Width / 2) / Math.Max(1, Table.ActualWidth);
            print.Cy = (Canvas.GetTop(view) + view.Height / 2) / Math.Max(1, Table.ActualHeight);
        }
        else if (_selecting)
            ToggleSelected(print);
        else if (_clickedId == print.Id && Environment.TickCount64 - _clickedAt <= GetDoubleClickTime())
        {
            _clickedId = null;
            var years = _years.Select(y => (y.Year, (IReadOnlyList<string>)y.Ids.Where(id => !Hidden.Contains(id)).ToList()));
            Frame.Navigate(typeof(ViewerPage), ViewerArgs.ForMemories(years, print.Id));
        }
        else
        {
            _clickedId = print.Id;
            _clickedAt = Environment.TickCount64;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetDoubleClickTime();

    private void EndDrag()
    {
        SetOverFolder(false);
        if (_dragged?.View?.RenderTransform is CompositeTransform t)
            t.ScaleX = t.ScaleY = 1;
        _dragged = null;
    }

    // ---- The red folder ----

    private bool IsOverFolder(Windows.Foundation.Point at) =>
        Folder.ActualWidth > 0 && Folder.TransformToVisual(Table).TransformBounds(new Windows.Foundation.Rect(0, 0, Folder.ActualWidth, Folder.ActualHeight)).Contains(at);

    private void SetOverFolder(bool over)
    {
        if (over == _overFolder)
            return;
        _overFolder = over;
        FolderTransform.ScaleX = FolderTransform.ScaleY = over ? 1.15 : 1;
        FolderTransform.Rotation = over ? 0 : -4;
        if (_dragged?.View is { } view)
            view.Opacity = over ? 0.6 : 1;
    }

    private void UpdateFolder()
    {
        var count = _yearOf.Keys.Count(Hidden.Contains);
        FolderCount.Text = count > 0 ? Ru.Photos(count) : T("пусто");
    }

    private async Task HideAsync(Print print)
    {
        if (print.View is { } view)
            view.Opacity = 1;
        Hidden.Add(print.Id);
        if (!Core.Demo.DemoMode.IsOn)
            AppServices.Settings.Save();
        _ids.Remove(print.Id);
        _selected.Remove(print.Id);
        _prints.Remove(print);
        if (print.View is not null)
            Table.Children.Remove(print.View);
        UpdateFolder();
        UpdateSelectionText();
        // The last print is gone: say there are none.
        if (_prints.Count == 0)
            await LayDeskAsync();
    }

    private void Folder_Tapped(object sender, TappedRoutedEventArgs e)
    {
        var hidden = _yearOf.Keys.Where(Hidden.Contains).ToList();
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem
        {
            Text = hidden.Count == 0 ? T("Папка пуста: сюда можно перетащить ненужное фото") : F("В папке {0} этого дня", Ru.Photos(hidden.Count)),
            IsEnabled = false,
        });
        if (hidden.Count > 0)
        {
            var back = new MenuFlyoutItem { Text = T("Вернуть все на стол"), Icon = new FontIcon { Glyph = "\uE7A7" } };
            back.Click += async (_, _) =>
            {
                Hidden.RemoveAll(hidden.Contains);
                if (!Core.Demo.DemoMode.IsOn)
                    AppServices.Settings.Save();
                await ShowAsync(_year);
            };
            menu.Items.Add(back);
        }
        menu.ShowAt(Folder);
    }

    // ---- Choosing photos for the picture ----

    private void SelectToggle_Click(object sender, RoutedEventArgs e) => SetSelecting(SelectToggle.IsChecked == true);

    private void SetSelecting(bool on)
    {
        _selecting = on;
        SelectToggle.IsChecked = on;
        SelectionBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        foreach (var print in _prints)
            if (print.Check is { } check)
                check.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionText();
    }

    private void ToggleSelected(Print print)
    {
        if (!_selected.Remove(print.Id))
            _selected.Add(print.Id);
        UpdateCheck(print);
        UpdateSelectionText();
    }

    private void UpdateCheck(Print print)
    {
        if (print.Check is not { } check)
            return;
        var on = _selected.Contains(print.Id);
        check.Children.Clear();
        check.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(0x44, 0, 0, 0)) });
        if (!on)
            return;
        check.Children.Add(new Ellipse { Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"], Stroke = new SolidColorBrush(Colors.White), StrokeThickness = 2 });
        check.Children.Add(new FontIcon { Glyph = "", FontSize = 13, Foreground = new SolidColorBrush(Colors.White) });
    }

    private void UpdateSelectionText()
    {
        SelectionText.Text = _selected.Count switch
        {
            0 => T("Щёлкайте по фото, чтобы отметить их, — из них получится картинка."),
            > MaxPicture => F("Выбрано {0} — в картинку войдут первые {1}.", Ru.Photos(_selected.Count), MaxPicture),
            _ => F("Выбрано {0}", Ru.Photos(_selected.Count)),
        };
    }

    private void CancelSelection_Click(object sender, RoutedEventArgs e)
    {
        _selected.Clear();
        foreach (var print in _prints)
            UpdateCheck(print);
        SetSelecting(false);
    }

    // ---- The picture ----

    private List<string> PictureIds => _selected.Take(MaxPicture).ToList();

    private async void Make_Click(object sender, RoutedEventArgs e)
    {
        if (_selected.Count == 0)
        {
            SelectionText.Text = T("Сначала отметьте хотя бы одно фото.");
            return;
        }
        await OpenPictureAsync();
    }

    private async Task OpenPictureAsync()
    {
        Composer.Visibility = Visibility.Visible;
        StatusText.Text = "";
        PictureRoot.Children.Clear();
        PictureBusy.IsActive = true;
        foreach (var id in PictureIds.Where(id => !_big.ContainsKey(id)))
            if (await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Preview), 1080) is { } image)
                _big[id] = image;
        PictureBusy.IsActive = false;
        RenderPicture();
    }

    private void Picture_Changed(object sender, object e) => RenderPicture();

    private void Picture_Click(object sender, RoutedEventArgs e) => RenderPicture();

    private void Reshuffle_Click(object sender, RoutedEventArgs e)
    {
        _pictureSeed++;
        RenderPicture();
    }

    private (int Width, int Height) PictureSize => Sizes[Math.Clamp(SizeBox?.SelectedIndex ?? 0, 0, Sizes.Length - 1)];

    private void RenderPicture()
    {
        if (PictureRoot is null || Composer?.Visibility != Visibility.Visible)
            return;
        var (width, height) = PictureSize;
        PictureRoot.Width = width;
        PictureRoot.Height = height;
        PictureRoot.Children.Clear();

        var (back, ink) = (BackgroundBox?.SelectedIndex ?? 0) switch
        {
            1 => (Color.FromArgb(255, 0xFB, 0xF8, 0xF3), Color.FromArgb(255, 0x4A, 0x3A, 0x28)),
            2 => (Color.FromArgb(255, 0x22, 0x20, 0x1E), Color.FromArgb(255, 0xF2, 0xEA, 0xDE)),
            _ => (Color.FromArgb(255, 0xE6, 0xD8, 0xC3), Color.FromArgb(255, 0x4A, 0x3A, 0x28)),
        };
        PictureRoot.Background = new SolidColorBrush(back);

        var desk = (LayoutChoice?.SelectedIndex ?? 0) == 0;
        var caption = CaptionBox?.IsChecked == true;
        var captionHeight = caption ? 230.0 : 0;
        const double margin = 56;
        var area = new Windows.Foundation.Rect(margin, margin, width - margin * 2, height - margin * 2 - captionHeight);
        var canvas = new Canvas { Width = width, Height = height };
        PictureRoot.Children.Add(canvas);

        var prints = PictureIds.Select(id => new Print(id, _yearOf.GetValueOrDefault(id))
        {
            Image = _big.GetValueOrDefault(id),
            Aspect = _big.GetValueOrDefault(id) is { PixelWidth: > 0, PixelHeight: > 0 } b ? b.PixelWidth / (double)b.PixelHeight : 4 / 3.0,
        }).ToList();

        if (desk)
            LayPictureDesk(canvas, prints, area);
        else
            LayPictureCollage(canvas, prints, area);

        if (caption)
        {
            var years = prints.Select(p => p.Year).Where(y => y > 0).Distinct().Order().ToList();
            var day = DateTime.Now.ToString("d MMMM", Russian);
            var line = years.Count switch
            {
                0 => day,
                1 => F("{0} {1} · {2} назад", day, years[0], Ru.Years(DateTime.Now.Year - years[0])),
                _ => F("{0} · {1} и {2}", day, string.Join(", ", years.SkipLast(1)), years[^1]),
            };
            var text = new StackPanel
            {
                Width = width,
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = T("В этот день"),
                        FontFamily = new FontFamily(desk ? "Segoe Print" : "Segoe UI Variable Display"),
                        FontWeight = desk ? FontWeights.Normal : FontWeights.SemiBold,
                        FontSize = 72,
                        Foreground = new SolidColorBrush(ink),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = line,
                        FontSize = 38,
                        Foreground = new SolidColorBrush(Color.FromArgb(0xB0, ink.R, ink.G, ink.B)),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = width - margin * 2,
                    },
                },
            };
            Canvas.SetTop(text, height - margin - captionHeight + 30);
            canvas.Children.Add(text);
        }
    }

    private void LayPictureDesk(Canvas canvas, List<Print> prints, Windows.Foundation.Rect area)
    {
        var (cols, rows) = Scatter(prints, area.Width / area.Height, new Random(_pictureSeed));
        foreach (var print in prints)
        {
            var (w, h) = PhotoSize(print, area.Width / cols, area.Height / rows, prints.Count == 1 ? 0.9 : 1.25);
            var view = MakePrint(print, liveShadow: false);
            var (fw, fh) = SizePrint(view, w, h);
            var left = Math.Clamp(area.X + print.Cx * area.Width - fw / 2, area.X, area.Right - fw);
            var top = Math.Clamp(area.Y + print.Cy * area.Height - fh / 2, area.Y, area.Bottom - fh);

            // A soft shadow drawn by hand: ThemeShadow does not reach a rendered image.
            for (var i = 3; i >= 1; i--)
            {
                var shadow = new Border
                {
                    Width = fw + i * 6, Height = fh + i * 6,
                    CornerRadius = new CornerRadius(4 + i * 3),
                    Background = new SolidColorBrush(Color.FromArgb((byte)(16 + (3 - i) * 10), 0, 0, 0)),
                    RenderTransform = new CompositeTransform { Rotation = print.Angle, CenterX = (fw + i * 6) / 2, CenterY = (fh + i * 6) / 2 },
                };
                Canvas.SetLeft(shadow, left - i * 3 + 6);
                Canvas.SetTop(shadow, top - i * 3 + 10);
                canvas.Children.Add(shadow);
            }
            Canvas.SetLeft(view, left);
            Canvas.SetTop(view, top);
            canvas.Children.Add(view);
        }
    }

    private static void LayPictureCollage(Canvas canvas, List<Print> prints, Windows.Foundation.Rect area)
    {
        var n = prints.Count;
        var tall = area.Height > area.Width * 1.3;
        var cols = tall
            ? n switch { 1 or 2 => 1, <= 8 => 2, _ => 3 }
            : n switch { 1 => 1, <= 4 => 2, <= 9 => 3, _ => 4 };
        var rows = (int)Math.Ceiling(n / (double)cols);
        const double gap = 14;
        var rowHeight = (area.Height - gap * (rows - 1)) / rows;
        for (var r = 0; r < rows; r++)
        {
            var inRow = prints.Skip(r * cols).Take(cols).ToList();
            var cellWidth = (area.Width - gap * (inRow.Count - 1)) / inRow.Count;
            for (var c = 0; c < inRow.Count; c++)
            {
                var print = inRow[c];
                var cell = new Grid
                {
                    Width = cellWidth, Height = rowHeight,
                    CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Color.FromArgb(0x20, 0x80, 0x80, 0x80)),
                    Children = { new Image { Source = print.Image, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } },
                };
                if (print.Year > 0)
                    cell.Children.Add(new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)),
                        CornerRadius = new CornerRadius(14),
                        Padding = new Thickness(12, 2, 12, 4),
                        Margin = new Thickness(14),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Child = new TextBlock { Text = print.Year.ToString(CultureInfo.InvariantCulture), FontSize = 26, Foreground = new SolidColorBrush(Colors.White) },
                    });
                Canvas.SetLeft(cell, area.X + c * (cellWidth + gap));
                Canvas.SetTop(cell, area.Y + r * (rowHeight + gap));
                canvas.Children.Add(cell);
            }
        }
    }

    // ---- Output ----

    private string FileName() => F("В этот день {0:yyyy-MM-dd HH-mm}", DateTime.Now);

    private void BackToDesk_Click(object sender, RoutedEventArgs e) => Composer.Visibility = Visibility.Collapsed;

    private async void Copy_Click(object sender, RoutedEventArgs e) => await RunAsync(T("Скопировано — вставьте в мессенджер (Ctrl+V)."), async image =>
        await ImageExport.CopyToClipboardAsync(image));

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, SuggestedFileName = FileName() };
        picker.FileTypeChoices.Add("JPEG", [".jpg"]);
        picker.FileTypeChoices.Add("PNG", [".png"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        if (await picker.PickSaveFileAsync() is not { } file)
            return;
        await RunAsync(T("Сохранено: ") + file.Path, async image =>
            await File.WriteAllBytesAsync(file.Path, await ImageExport.EncodeAsync(image, jpeg: !file.FileType.Equals(".png", StringComparison.OrdinalIgnoreCase))));
    }

    private async Task RunAsync(string done, Func<(byte[] Bgra, int Width, int Height), Task> action)
    {
        CopyButton.IsEnabled = SaveButton.IsEnabled = false;
        try
        {
            var (w, h) = PictureSize;
            await action(await ImageExport.RenderAsync(PictureRoot, w, h));
            StatusText.Text = done;
        }
        catch (Exception ex)
        {
            StatusText.Text = T("Не получилось: ") + ex.Message;
        }
        finally
        {
            CopyButton.IsEnabled = SaveButton.IsEnabled = true;
        }
    }
}
