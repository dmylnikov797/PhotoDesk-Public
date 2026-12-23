using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using Windows.System;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// Keyboard-driven culling: rate 1–5, favorite, reject (Immich rating -1), compare similar shots.
/// Decisions are saved immediately (queued when offline); rejected photos are dealt with at the end.
/// </summary>
public sealed partial class CullPage : Page, IBackHandler
{
    private const double BurstGapSeconds = 3;
    private const int MaxCompare = 4;
    private const int PrefetchRadius = 2;

    private readonly Stack<UndoEntry> _undo = new();
    private readonly List<Task> _sends = [];
    private List<CullItem> _items = [];
    private List<CullItem>? _compare;
    private List<ScrollViewer> _compareScrollers = [];
    private int _index = -1;
    private int _version;
    private bool _syncingZoom;
    private bool _finishing;

    private sealed record UndoEntry(CullItem Item, int? Rating, bool IsFavorite, bool Touched);

    public CullPage()
    {
        InitializeComponent();

        for (var n = 1; n <= 5; n++)
        {
            var stars = n;
            AddShortcut(VirtualKey.Number0 + n, () => OnDigit(stars));
            AddShortcut(VirtualKey.NumberPad0 + n, () => OnDigit(stars));
        }
        AddShortcut(VirtualKey.Number0, () => SetRating(null, advance: false));
        AddShortcut(VirtualKey.NumberPad0, () => SetRating(null, advance: false));
        AddShortcut(VirtualKey.F, ToggleFavorite);
        AddShortcut(VirtualKey.X, ToggleReject);
        AddShortcut(VirtualKey.Right, () => Step(1));
        AddShortcut(VirtualKey.Left, () => Step(-1));
        AddShortcut(VirtualKey.Space, NextUnreviewed);
        AddShortcut(VirtualKey.Z, Undo);
        AddShortcut(VirtualKey.Z, Undo, VirtualKeyModifiers.Control);
        AddShortcut(VirtualKey.C, ToggleCompare);
        AddShortcut(VirtualKey.Escape, () =>
        {
            if (_compare is not null) ExitCompare();
            else _ = FinishAsync();
        });

        // Keyboard shortcuts need a focused element inside the page after navigation.
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Loaded += (_, _) => Focus(FocusState.Programmatic);
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Window?.SetImmersive(true);
        if (e.Parameter is CullArgs args)
            await LoadAsync(args);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => App.Window?.SetImmersive(false);

    private void AddShortcut(VirtualKey key, Action action, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            action();
            e.Handled = true;
        };
        // Otherwise WinUI shows the shortcut ("Esc", "Ctrl+A"…) as a tooltip over the whole page.
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        KeyboardAccelerators.Add(accelerator);
    }

    private async Task LoadAsync(CullArgs args)
    {
        TitleText.Text = T("Отбор · ") + args.Title;
        AutoAdvanceToggle.IsChecked = AppServices.Settings.Current.CullAutoAdvance;

        var assets = await AppServices.Library.GetAssetsAsync(args.Ids);
        if (assets.Count == 0) // no local library yet: work from ids only
            assets = args.Ids.Select(id => new LibraryAsset(id, "", false, false, 1, null)).ToList();
        var ratings = await AppServices.Library.GetRatingsAsync(args.Ids);

        _items = assets.Select(a => new CullItem(a, ratings.TryGetValue(a.Id, out var r) ? r : null)).ToList();
        _undo.Clear();
        Strip.ItemsSource = _items;
        var first = _items.FindIndex(i => !i.IsReviewed);
        Show(first >= 0 ? first : 0);
    }

    private CullItem? Current => _index >= 0 && _index < _items.Count ? _items[_index] : null;

    // ---- Showing a photo ----

    private async void Show(int index)
    {
        if (_items.Count == 0)
            return;
        if (Current is { } previous)
            previous.IsCurrent = false;
        _index = Math.Clamp(index, 0, _items.Count - 1);
        var item = _items[_index];
        item.IsCurrent = true;
        Strip.ScrollIntoView(item, ScrollIntoViewAlignment.Default);
        UpdateBadges();
        UpdateProgress();

        var version = ++_version;
        Scroller.ChangeView(0, 0, 1f, disableAnimation: true);
        var thumb = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(item.Id, MediaKind.Thumbnail));
        if (version != _version) return;
        if (thumb is not null) Photo.Source = thumb;
        var preview = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(item.Id, MediaKind.Preview));
        if (version != _version) return;
        if (preview is not null) Photo.Source = preview;

        for (var d = 1; d <= PrefetchRadius; d++)
        {
            if (_index + d < _items.Count) AppServices.Media.Prefetch(_items[_index + d].Id, MediaKind.Preview);
            if (_index - d >= 0) AppServices.Media.Prefetch(_items[_index - d].Id, MediaKind.Preview);
        }
    }

    private void UpdateBadges()
    {
        if (Current is not { } item)
            return;
        RejectBadge.Visibility = Ui.Visible(item.IsRejected);
        StarsBadge.Visibility = Ui.Visible(item.IsRated);
        StarsText.Text = item.StarsText;
        FavoriteBadge.Visibility = Ui.Visible(item.IsFavorite);
    }

    private void UpdateProgress()
    {
        var reviewed = _items.Count(i => i.IsReviewed);
        var rated = _items.Count(i => i.IsRated);
        var favorites = _items.Count(i => i.IsFavorite);
        var rejected = _items.Count(i => i.IsRejected);
        ProgressText.Text = F("{0:N0} из {1:N0} · разобрано {2:N0} · ★ {3:N0} · ♥ {4:N0} · ✕ {5:N0}", _index + 1, _items.Count, reviewed, rated, favorites, rejected);
    }

    private void Step(int delta)
    {
        if (_compare is not null)
            return;
        var only = UnreviewedToggle.IsChecked == true;
        for (var i = _index + delta; i >= 0 && i < _items.Count; i += delta)
        {
            if (!only || !_items[i].IsReviewed)
            {
                Show(i);
                return;
            }
        }
    }

    private void NextUnreviewed()
    {
        for (var k = 1; k <= _items.Count; k++)
        {
            var i = (_index + k) % _items.Count;
            if (!_items[i].IsReviewed)
            {
                Show(i);
                return;
            }
        }
        ProgressText.Text = T("Всё разобрано. Нажмите «Завершить».");
    }

    // ---- Decisions ----

    private void OnDigit(int n)
    {
        if (_compare is not null)
            PickInCompare(n);
        else
            SetRating(n, advance: true);
    }

    private void ToggleReject()
    {
        if (Current is { } item)
            SetRating(item.IsRejected ? null : LibraryOp.Rejected, advance: true);
    }

    private void SetRating(int? rating, bool advance)
    {
        if (Current is not { } item || _compare is not null)
            return;
        Remember(item);
        ApplyRating([item], rating);
        UpdateBadges();
        UpdateProgress();
        if (advance && AutoAdvanceToggle.IsChecked == true)
            Step(1);
    }

    private void ToggleFavorite()
    {
        if (Current is not { } item || _compare is not null)
            return;
        Remember(item);
        item.IsFavorite = !item.IsFavorite;
        item.Touched = true;
        Send(new LibraryOp(LibraryOp.Favorite, [item.Id], item.IsFavorite));
        UpdateBadges();
        UpdateProgress();
    }

    private void ApplyRating(IReadOnlyList<CullItem> items, int? rating)
    {
        foreach (var item in items)
        {
            item.SetRating(rating);
            item.Touched = true;
        }
        Send(new LibraryOp(LibraryOp.Rating, items.Select(i => i.Id).ToArray(), Value: rating?.ToString()));
    }

    /// <summary>Saves a decision in the background (offline it is queued by the library).</summary>
    private void Send(LibraryOp op)
    {
        var task = SendCore(op);
        _sends.Add(task);
    }

    private async Task SendCore(LibraryOp op)
    {
        try
        {
            await AppServices.Library.ApplyAsync(op);
        }
        catch (Exception ex)
        {
            ProgressText.Text = T("Не удалось сохранить: ") + ex.Message;
        }
    }

    private void Remember(CullItem item) => _undo.Push(new UndoEntry(item, item.GetRating(), item.IsFavorite, item.Touched));

    private void Undo()
    {
        if (_compare is not null || !_undo.TryPop(out var entry))
            return;
        var item = entry.Item;
        if (item.GetRating() != entry.Rating)
        {
            item.SetRating(entry.Rating);
            Send(new LibraryOp(LibraryOp.Rating, [item.Id], Value: entry.Rating?.ToString()));
        }
        if (item.IsFavorite != entry.IsFavorite)
        {
            item.IsFavorite = entry.IsFavorite;
            Send(new LibraryOp(LibraryOp.Favorite, [item.Id], entry.IsFavorite));
        }
        item.Touched = entry.Touched;
        Show(_items.IndexOf(item));
    }

    // ---- Compare similar shots ----

    private void Compare_Click(object sender, RoutedEventArgs e) => ToggleCompare();

    private void ToggleCompare()
    {
        if (_compare is not null)
            ExitCompare();
        else
            EnterCompare();
    }

    /// <summary>Photos taken within a few seconds of each other around the current one (a burst), 2–4 of them.</summary>
    private List<CullItem> BurstAroundCurrent()
    {
        int start = _index, end = _index;
        while (start > 0 && Close(_items[start - 1], _items[start])) start--;
        while (end < _items.Count - 1 && Close(_items[end], _items[end + 1])) end++;

        if (end - start + 1 < 2) // not a burst: compare with the next photo
            end = Math.Min(_items.Count - 1, _index + 1);
        if (end - start + 1 > MaxCompare)
        {
            start = Math.Max(start, Math.Min(_index, end - MaxCompare + 1));
            end = start + MaxCompare - 1;
        }
        return _items.GetRange(start, end - start + 1);

        static bool Close(CullItem a, CullItem b) =>
            a.GetTaken() is { } ta && b.GetTaken() is { } tb && Math.Abs((ta - tb).TotalSeconds) <= BurstGapSeconds;
    }

    private void EnterCompare()
    {
        var set = BurstAroundCurrent();
        if (set.Count < 2)
            return;
        _compare = set;
        _compareScrollers = [];
        CompareView.Children.Clear();
        CompareView.ColumnDefinitions.Clear();

        for (var k = 0; k < set.Count; k++)
        {
            CompareView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pane = BuildComparePane(set[k], k + 1);
            Grid.SetColumn(pane, k);
            CompareView.Children.Add(pane);
        }
        SingleView.Visibility = Visibility.Collapsed;
        CompareView.Visibility = Visibility.Visible;
        CompareHint.Visibility = Visibility.Visible;
    }

    private Grid BuildComparePane(CullItem item, int number)
    {
        var pane = new Grid { CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(ColorHelper.FromArgb(0x22, 0xFF, 0xFF, 0xFF)) };
        var host = new Grid();
        var image = new Image { Stretch = Stretch.Uniform };
        host.Children.Add(image);
        var scroller = new ScrollViewer
        {
            ZoomMode = ZoomMode.Enabled, MinZoomFactor = 1, MaxZoomFactor = 8, IsTabStop = false,
            HorizontalScrollMode = ScrollMode.Auto, VerticalScrollMode = ScrollMode.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            Content = host,
        };
        scroller.SizeChanged += (_, e) => { host.Width = e.NewSize.Width; host.Height = e.NewSize.Height; };
        scroller.ViewChanged += (_, _) => SyncZoom(scroller);
        _compareScrollers.Add(scroller);
        pane.Children.Add(scroller);

        var pick = new Button
        {
            Content = F("{0} · Лучший", number),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
        };
        pick.Click += (_, _) => PickInCompare(number);
        pane.Children.Add(pick);

        if (item.IsRejected || item.IsRated)
        {
            pane.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(10), Padding = new Thickness(10, 4, 10, 4), CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(item.IsRejected ? ColorHelper.FromArgb(0xE5, 0xD1, 0x34, 0x38) : ColorHelper.FromArgb(0xAA, 0, 0, 0)),
                Child = new TextBlock { Text = item.IsRejected ? T("✕ Отклонено") : item.StarsText },
            });
        }

        _ = LoadPaneImageAsync(image, item.Id);
        return pane;
    }

    private static async Task LoadPaneImageAsync(Image image, string id)
    {
        image.Source = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Thumbnail));
        var preview = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Preview));
        if (preview is not null)
            image.Source = preview;
    }

    /// <summary>Zooming or panning one photo applies the same view to the others.</summary>
    private void SyncZoom(ScrollViewer source)
    {
        if (_syncingZoom)
            return;
        _syncingZoom = true;
        foreach (var other in _compareScrollers.Where(s => s != source))
            other.ChangeView(source.HorizontalOffset, source.VerticalOffset, source.ZoomFactor, disableAnimation: true);
        _syncingZoom = false;
    }

    /// <summary>Keeps the chosen photo and rejects the rest of the compared set.</summary>
    private void PickInCompare(int number)
    {
        if (_compare is not { } set || number < 1 || number > set.Count)
            return;
        var best = set[number - 1];
        foreach (var item in set)
            Remember(item);
        if (best.IsRejected)
            ApplyRating([best], null);
        best.Touched = true;
        ApplyRating(set.Where(i => i != best).ToList(), LibraryOp.Rejected);

        var after = _items.IndexOf(set[^1]) + 1;
        ExitCompare();
        Show(Math.Min(after, _items.Count - 1));
    }

    private void ExitCompare()
    {
        _compare = null;
        _compareScrollers = [];
        CompareView.Children.Clear();
        CompareView.Visibility = Visibility.Collapsed;
        CompareHint.Visibility = Visibility.Collapsed;
        SingleView.Visibility = Visibility.Visible;
        UpdateBadges();
        UpdateProgress();
    }

    // ---- Finishing: what to do with rejected photos ----

    private async void Finish_Click(object sender, RoutedEventArgs e) => await FinishAsync();

    /// <summary>"Back" leaves the comparison first, then finishes culling (with the question about rejected photos).</summary>
    public bool TryGoBack()
    {
        if (_compare is not null)
            ExitCompare();
        else
            _ = FinishAsync();
        return true;
    }

    private async Task FinishAsync()
    {
        if (_finishing)
            return;
        _finishing = true;
        try
        {
            await Task.WhenAll(_sends);
            var rejected = _items.Where(i => i.IsRejected).Select(i => i.Id).ToArray();
            var reviewed = _items.Count(i => i.IsReviewed);

            if (rejected.Length > 0)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ElementTheme.Default,
                    Title = T("Отбор завершён"),
                    Content = F("Разобрано {0} из {1:N0}. Отклонено {2} — что с ними сделать?\n\n", Ru.Photos(reviewed), _items.Count, Ru.Photos(rejected.Length))
                              + T("«Оставить» сохранит пометку «отклонено» в Immich: такие фото можно будет найти позже."),
                    PrimaryButtonText = T("В корзину"),
                    SecondaryButtonText = T("В архив"),
                    CloseButtonText = T("Оставить"),
                    DefaultButton = ContentDialogButton.Close,
                };
                var choice = await dialog.ShowAsync();
                try
                {
                    if (choice == ContentDialogResult.Primary)
                        await AppServices.Library.ApplyAsync(new LibraryOp(LibraryOp.Trash, rejected));
                    else if (choice == ContentDialogResult.Secondary)
                        await AppServices.Library.ApplyAsync(new LibraryOp(LibraryOp.Visibility, rejected, Value: "archive"));
                }
                catch (Exception ex)
                {
                    ProgressText.Text = T("Не получилось: ") + ex.Message;
                    return;
                }
            }

            if (Frame.CanGoBack)
                Frame.GoBack();
        }
        finally
        {
            _finishing = false;
        }
    }

    // ---- UI events ----

    private void Strip_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is CullItem item && _compare is null)
            Show(_items.IndexOf(item));
    }

    private void Strip_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is CullItem item)
            item.Load();
    }

    private void UnreviewedToggle_Click(object sender, RoutedEventArgs e)
    {
        if (UnreviewedToggle.IsChecked == true && Current is { IsReviewed: true })
            NextUnreviewed();
    }

    private void AutoAdvanceToggle_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Settings.Current.CullAutoAdvance = AutoAdvanceToggle.IsChecked == true;
        AppServices.Settings.Save();
    }

    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ImageHost.Width = e.NewSize.Width;
        ImageHost.Height = e.NewSize.Height;
    }
}
