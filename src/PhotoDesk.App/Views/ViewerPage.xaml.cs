using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Controls;
using PhotoDesk.Core;
using PhotoDesk.Core.Editing;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using Windows.System;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>
/// Full-screen viewer: shows the cached thumbnail instantly, then swaps in the preview.
/// I toggles the info panel, F toggles favorite, Delete moves the photo to the trash (Ctrl+Z brings it back).
/// </summary>
public sealed partial class ViewerPage : Page, IBackHandler
{
    private const int PrefetchRadius = 2;

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;
    private static bool s_infoOpen;

    private IReadOnlyList<string> _ids = [];
    private Dictionary<string, int>? _memoryYears;
    private IReadOnlyList<string>? _stripIds;
    private List<MemoryThumbnail> _memoryThumbnails = [];
    private MemoryThumbnail? _currentThumbnail;
    private int _index;
    private int _version;
    private AssetDetailDto? _detail;
    private ConnectedAnimation? _openAnimation;

    public ViewerPage()
    {
        InitializeComponent();

        // Accelerators are window-wide while the page is shown, so they work regardless of keyboard focus.
        AddShortcut(VirtualKey.Escape, GoBack);
        AddShortcut(VirtualKey.Back, GoBack);
        AddShortcut(VirtualKey.PageDown, () => Step(1));
        AddShortcut(VirtualKey.PageUp, () => Step(-1));
        // Arrows are taken in the tunneling phase: otherwise the zoom ScrollViewer and the buttons
        // (XY focus navigation) consume them once they have focus.
        PreviewKeyDown += OnPreviewKeyDown;
        AddShortcut(VirtualKey.Home, () => _ = ShowAsync(0));
        AddShortcut(VirtualKey.End, () => _ = ShowAsync(_ids.Count - 1));
        AddShortcut(VirtualKey.I, () => SetInfoOpen(!s_infoOpen));
        AddShortcut(VirtualKey.F, ToggleFavorite);
        AddShortcut(VirtualKey.Delete, TrashCurrent);
        for (var n = 0; n <= 5; n++)
        {
            var stars = n;
            AddShortcut(VirtualKey.Number0 + n, () => SetRating(stars == 0 ? null : stars, fromKey: true));
            AddShortcut(VirtualKey.NumberPad0 + n, () => SetRating(stars == 0 ? null : stars, fromKey: true));
        }
        BuildStars();
        AddShortcut(VirtualKey.Z, UndoTrash, VirtualKeyModifiers.Control);
        AddShortcut((VirtualKey)219, () => _ = RotateAsync(-90)); // [
        AddShortcut((VirtualKey)221, () => _ = RotateAsync(90));  // ]
        AddShortcut(VirtualKey.C, () => _ = OpenCropAsync());
        AddShortcut(VirtualKey.E, () => _ = OpenEnhanceAsync());
        AddShortcut(VirtualKey.C, CopyToClipboard, VirtualKeyModifiers.Control);
        AddShortcut(VirtualKey.Space, ToggleVideo);
        AddShortcut(VirtualKey.Enter, () => { if (IsCropping) _ = ApplyCropAsync(); });


        // After navigation the previously focused tile is gone; without a focused element
        // keyboard shortcuts (Esc, arrows, I, F) would not reach the page.
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Loaded += (_, _) => Focus(FocusState.Programmatic);
        // The right-click menu can pick the photo too: keep the button in step.
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        App.Window?.SetImmersive(true);
        try { _openAnimation = ConnectedAnimationService.GetForCurrentView().GetAnimation(PhotoTimeline.OpenAnimationKey); }
        catch (Exception) { _openAnimation = null; }

        SetInfoOpen(s_infoOpen);
        EditService.AssetEdited += OnAssetEdited;
        if (e.Parameter is ViewerArgs args)
        {
            _ids = args.Ids;
            _memoryYears = args.MemoryYears?.ToDictionary();
            MemoryStrip.Visibility = Ui.Visible(_memoryYears is not null);
            _ = ShowFirstAsync(args.Index);
        }
    }

    private async Task ShowFirstAsync(int index)
    {
        await ShowAsync(index);
        // Demo screenshots: open the info panel or the crop tool right away.
        if (Core.Demo.DemoMode.StartPage == "viewer")
            SetInfoOpen(true);
        else if (Core.Demo.DemoMode.StartPage == "crop")
            await OpenCropAsync();
        else if (Core.Demo.DemoMode.StartPage == "enhance")
            await OpenEnhanceAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        if (IsEnhancing)
            CloseEnhance();
        StopVideo();
        _openAnimation?.Cancel();
        EditService.AssetEdited -= OnAssetEdited;
        App.Window?.SetImmersive(false);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Esc while a video plays: the player would take it for itself. Full screen is left first, then the video closes.
        if (e.Key == VirtualKey.Escape && Video.Visibility == Visibility.Visible)
        {
            if (Video.IsFullWindow)
                Video.IsFullWindow = false;
            else
                GoBack();
            e.Handled = true;
            return;
        }
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right) || IsCropping || IsEnhancing
            || FocusManager.GetFocusedElement(XamlRoot) is TextBox or RichEditBox)
            return;
        Step(e.Key == VirtualKey.Right ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>Right click on the photo: menu with "copy to the clipboard".</summary>
    private void Scroller_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (_ids.Count == 0 || IsCropping || IsEnhancing)
            return;
        e.Handled = true;
        PhotoClipboard.ShowMenu(Scroller, e.GetPosition(Scroller), _ids[_index], _detail?.Type == "VIDEO");
    }

    /// <summary>Ctrl+C: the current photo to the clipboard.</summary>
    private async void CopyToClipboard()
    {
        if (_ids.Count == 0 || IsCropping || IsEnhancing || _detail?.Type == "VIDEO")
            return;
        PhotoClipboard.Toast(XamlRoot, T("Копируем фото…"), 0);
        try
        {
            await PhotoClipboard.CopyAsync(_ids[_index]);
            PhotoClipboard.Toast(XamlRoot, T("Фото скопировано — вставьте его (Ctrl+V) в сообщение, документ или папку"), 2600);
        }
        catch (Exception ex)
        {
            PhotoClipboard.Toast(XamlRoot, T("Не удалось скопировать: ") + ex.Message, 4000);
        }
    }

    private void AddShortcut(VirtualKey key, Action action, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            if (FocusManager.GetFocusedElement(XamlRoot) is TextBox)
                return; // typing a description or a comment
            if (IsEnhancing && key is not (VirtualKey.Escape or VirtualKey.Back))
                return; // let the focused editor control handle navigation and activation keys
            action();
            e.Handled = true;
        };
        // Otherwise WinUI shows the shortcut ("Esc", "Ctrl+A"…) as a tooltip over the whole page.
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        KeyboardAccelerators.Add(accelerator);
    }

    private void UpdateMemoryStrip()
    {
        if (_memoryYears is null)
            return;

        if (!ReferenceEquals(_stripIds, _ids))
        {
            _stripIds = _ids;
            _currentThumbnail = null;
            _memoryThumbnails = new List<MemoryThumbnail>(_ids.Count);
            int? previousYear = null;
            foreach (var id in _ids)
            {
                int? year = _memoryYears.TryGetValue(id, out var value) ? value : null;
                _memoryThumbnails.Add(new MemoryThumbnail(id, year == previousYear ? null : year));
                previousYear = year;
            }
            MemoryStrip.ItemsSource = _memoryThumbnails;
        }

        var current = _memoryThumbnails[_index];
        if (current == _currentThumbnail)
            return;
        if (_currentThumbnail is not null)
            _currentThumbnail.IsCurrent = false;
        _currentThumbnail = current;
        current.IsCurrent = true;
        MemoryStrip.ScrollIntoView(current);
    }

    private void MemoryStrip_Loaded(object sender, RoutedEventArgs e)
    {
        if (_currentThumbnail is not null)
            MemoryStrip.ScrollIntoView(_currentThumbnail);
    }

    private void MemoryStrip_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not MemoryThumbnail thumbnail)
            return;
        if (args.InRecycleQueue)
            thumbnail.Photo.Unload();
        else
            thumbnail.Photo.Load();
    }

    private void MemoryStrip_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is MemoryThumbnail thumbnail && !IsCropping && !IsEnhancing
            && _memoryThumbnails.IndexOf(thumbnail) is var index && index >= 0 && index != _index)
            _ = ShowAsync(index);
    }

    private void MemoryStrip_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var wheel = e.GetCurrentPoint(MemoryStrip).Properties;
        if (wheel.IsHorizontalMouseWheel || VisualTree.FindDescendant<ScrollViewer>(MemoryStrip) is not { } scroll)
            return;
        scroll.ChangeView(scroll.HorizontalOffset - wheel.MouseWheelDelta, null, null, disableAnimation: true);
        e.Handled = true;
    }

    private async Task ShowAsync(int index)
    {
        if (_ids.Count == 0 || IsEnhancing)
            return;

        _index = Math.Clamp(index, 0, _ids.Count - 1);
        UpdateMemoryStrip();
        var version = ++_version;
        var id = _ids[_index];

        CounterText.Text = F("{0:N0} из {1:N0}", _index + 1, _ids.Count);
        DateText.Text = "";
        PrevButton.Visibility = Ui.Visible(_index > 0);
        NextButton.Visibility = Ui.Visible(_index < _ids.Count - 1);
        Scroller.ChangeView(0, 0, 1f, disableAnimation: true);
        ResetPhotoTransform();
        StopVideo();
        Busy.IsActive = true;
        _ = LoadDetailsAsync(id, version);

        var thumb = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Thumbnail));
        if (version != _version)
            return;
        if (thumb is not null)
        {
            Photo.Source = thumb;
            StartOpenAnimation();
        }

        // Offline, a preview that was never opened is not cached: the thumbnail stays on screen.
        var preview = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Preview));
        if (version != _version)
            return;
        if (preview is not null)
            Photo.Source = preview;
        Busy.IsActive = false;
        StartOpenAnimation();

        for (var d = 1; d <= PrefetchRadius; d++)
        {
            if (_index + d < _ids.Count) AppServices.Media.Prefetch(_ids[_index + d], MediaKind.Preview);
            if (_index - d >= 0) AppServices.Media.Prefetch(_ids[_index - d], MediaKind.Preview);
        }
    }

    /// <summary>The tile that was clicked "grows" into the full-screen photo (only for the first photo shown).</summary>
    private void StartOpenAnimation()
    {
        if (_openAnimation is not { } animation)
            return;
        _openAnimation = null;
        Photo.UpdateLayout();
        animation.Configuration = new DirectConnectedAnimationConfiguration();
        animation.TryStart(Photo);
    }

    // ---- Details / info panel ----

    private async Task LoadDetailsAsync(string id, int version)
    {
        _detail = null;
        ShowStars(Ratings.Get(id));
        FavoriteIcon.Glyph = "";
        if (s_infoOpen)
            InfoContent.Children.Clear();

        AssetDetailDto? detail;
        try
        {
            // Server when online (includes tags), local library when offline.
            detail = await AppServices.Library.GetAssetDetailAsync(id);
        }
        catch (Exception)
        {
            return;
        }
        if (detail is null || version != _version)
            return;

        _detail = detail;
        TrashButton.Visibility = Ui.Collapsed(detail.IsTrashed);
        ShowVideoControls(detail);
        // A video starts playing as soon as it is opened (when the server is reachable).
        if (detail.Type == "VIDEO" && AppServices.Connection.Client is not null && !IsCropping && !IsEnhancing)
            PlayVideo(detail.Id, liveOnly: false);
        FavoriteIcon.Glyph = detail.IsFavorite ? "" : "";
        ShowStars(detail.ExifInfo?.Rating);
        var taken = detail.ExifInfo?.DateTimeOriginal is { } original ? original.ToLocalTime() : detail.LocalDateTime;
        DateText.Text = taken is { } t ? t.ToString("d MMMM yyyy, HH:mm", RuCulture) : "";
        if (s_infoOpen)
            RenderInfo(detail);
    }

    private void SetInfoOpen(bool open)
    {
        s_infoOpen = open;
        InfoToggle.IsChecked = open;
        InfoPanel.Visibility = Ui.Visible(open);
        if (open && _detail is not null)
            RenderInfo(_detail);
    }

    private void InfoToggle_Click(object sender, RoutedEventArgs e) => SetInfoOpen(InfoToggle.IsChecked == true);

    private void RenderInfo(AssetDetailDto d)
    {
        var exif = d.ExifInfo;
        InfoContent.Children.Clear();
        InfoContent.Children.Add(new TextBlock { Text = T("Информация"), FontSize = 20, FontWeight = FontWeights.SemiBold });

        var taken = exif?.DateTimeOriginal is { } original ? original.ToLocalTime() : d.LocalDateTime;
        if (taken is { } t)
            AddRow("", Capitalize(t.ToString("dddd, d MMMM yyyy", RuCulture)), t.ToString("HH:mm", RuCulture) + (exif?.TimeZone is { } tz ? " · " + tz : ""));
        InfoContent.Children.Add(BuildDateEditor(d.Id, taken));

        if (exif?.Rating is { } rating and (>= 1 or -1))
            AddRow("", rating == -1 ? T("Отклонено при отборе") : new string('★', rating) + new string('☆', 5 - rating), T("Рейтинг"));

        InfoContent.Children.Add(BuildDescription(d.Id, exif?.Description ?? ""));

        if (d.People.Count(p => !string.IsNullOrWhiteSpace(p.Name)) > 0)
            InfoContent.Children.Add(BuildPeople(d.People.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList()));

        var size = new List<string>();
        var w = exif?.ExifImageWidth ?? d.Width;
        var h = exif?.ExifImageHeight ?? d.Height;
        if (w is > 0 && h is > 0)
        {
            size.Add($"{w} × {h}");
            size.Add(F("{0:0.#} МП", w.Value * (double)h.Value / 1_000_000));
        }
        if (exif?.FileSizeInByte is > 0)
            size.Add(F("{0:0.#} МБ", exif.FileSizeInByte.Value / 1024d / 1024d));
        AddRow("", d.OriginalFileName, string.Join(" · ", size));

        var camera = string.Join(" ", new[] { exif?.Make, exif?.Model }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (camera.Length > 0)
        {
            var settings = new List<string>();
            if (exif!.FNumber is > 0) settings.Add($"f/{exif.FNumber:0.#}");
            if (!string.IsNullOrWhiteSpace(exif.ExposureTime)) settings.Add(exif.ExposureTime + T(" с"));
            if (exif.FocalLength is > 0) settings.Add(F("{0:0.#} мм", exif.FocalLength));
            if (exif.Iso is > 0) settings.Add($"ISO {exif.Iso}");
            var lines = string.Join(" · ", settings);
            if (!string.IsNullOrWhiteSpace(exif.LensModel))
                lines = exif.LensModel + (lines.Length > 0 ? "\n" + lines : "");
            AddRow("", camera, lines);
        }

        var place = string.Join(", ", new[] { exif?.City, exif?.State, exif?.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (place.Length > 0 || exif?.Latitude is not null)
        {
            var coords = exif?.Latitude is { } lat && exif.Longitude is { } lon
                ? string.Create(CultureInfo.InvariantCulture, $"{lat:0.#####}, {lon:0.#####}") : "";
            AddRow("", place.Length > 0 ? place : T("Координаты"), coords);
        }

        if (d.Tags.Count > 0)
        {
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(new TextBlock { Text = T("Теги"), FontWeight = FontWeights.SemiBold });
            var wrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var tag in d.Tags)
            {
                wrap.Children.Add(new Border
                {
                    Style = (Style)Application.Current.Resources["PillStyle"],
                    Child = new TextBlock { Text = string.IsNullOrEmpty(tag.Value) ? tag.Name : tag.Value, FontSize = 12 },
                });
            }
            panel.Children.Add(new ScrollViewer
            {
                Content = wrap,
                HorizontalScrollMode = ScrollMode.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
            });
            InfoContent.Children.Add(panel);
        }

        var comments = new StackPanel { Spacing = 10 };
        InfoContent.Children.Add(comments);
        _ = LoadCommentsAsync(d.Id, comments);
    }

    // ---- Date taken ----

    /// <summary>"Change date" under the date row: opens the date form.</summary>
    private UIElement BuildDateEditor(string assetId, DateTime? current)
    {
        var link = new HyperlinkButton
        {
            Content = current is null ? T("Указать дату") : T("Изменить дату"),
            Padding = new Thickness(0),
            FontSize = 12,
            Margin = new Thickness(38, -12, 0, 0),
        };
        link.Click += async (_, _) => await EditDateAsync(assetId, current);
        return link;
    }

    /// <summary>
    /// The date form: the date typed by hand — a full date, a month and year, or only a year (old prints and scans
    /// often have no more) — and an optional time. Below, what will be saved, as it's typed.
    /// </summary>
    private async Task EditDateAsync(string assetId, DateTime? current)
    {
        var date = new TextBox
        {
            Header = T("Дата"),
            PlaceholderText = T("12.06.1987, 06.1987 или 1987"),
            Text = current is { } c ? c.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var time = new TextBox
        {
            Header = T("Время (если известно)"),
            PlaceholderText = "14:30",
            Text = current is { } t && t.TimeOfDay != TimeSpan.FromHours(12) ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : "",
            Width = 200,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = SecondaryBrush,
        };
        var error = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        };
        // What will be saved, shown while typing.
        void Preview()
        {
            error.Visibility = Visibility.Collapsed;
            hint.Text = date.Text.Trim().Length == 0
                ? T("Можно и словами: «12 июня 1987», «июнь 1987». Если известен только год или месяц — введите только их.")
                : !TypedDate.TryParse(date.Text, time.Text, out var value, out var precision)
                    ? T("Не похоже на дату. Примеры: 12.06.1987, 06.1987, 1987, 12 июня 1987; время — 14:30.")
                    : precision switch
                    {
                        DatePrecision.Year => F("{0} год — фото встанет на 1 июля этого года.", value.Year),
                        DatePrecision.Month => F("{0} {1} — фото встанет на 15-е число этого месяца.", RuCulture.TextInfo.ToTitleCase(value.ToString("MMMM", RuCulture)), value.Year),
                        DatePrecision.Day => F("{0}, время не известно — фото встанет на полдень.", value.ToString("d MMMM yyyy", RuCulture)),
                        _ => $"{value.ToString("d MMMM yyyy, HH:mm", RuCulture)}.",
                    };
        }
        date.TextChanged += (_, _) => Preview();
        time.TextChanged += (_, _) => Preview();
        Preview();

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Дата съёмки"),
            Content = new StackPanel { Spacing = 14, MinWidth = 340, Children = { date, time, hint, error } },
            PrimaryButtonText = T("Сохранить"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.Opened += (_, _) => { date.Focus(FocusState.Programmatic); date.SelectAll(); };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (!TypedDate.TryParse(date.Text, time.Text, out var value, out DatePrecision _))
            {
                error.Text = date.Text.Trim().Length == 0 ? T("Введите дату.") : T("Не получается прочитать дату — посмотрите примеры выше.");
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            if (value > DateTime.Now)
            {
                error.Text = T("Дата не может быть в будущем.");
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                await AppServices.Library.SetDateTakenAsync(assetId, value);
                if (_detail?.Id == assetId)
                {
                    _detail.LocalDateTime = value;
                    if (_detail.ExifInfo is { } exif)
                        exif.DateTimeOriginal = new DateTimeOffset(value, TimeZoneInfo.Local.GetUtcOffset(value)).UtcDateTime;
                    DateText.Text = value.ToString("d MMMM yyyy, HH:mm", RuCulture);
                    RenderInfo(_detail);
                }
            }
            catch (Exception ex)
            {
                error.Text = T("Не удалось сохранить: ") + ex.Message;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
    }

    // ---- Description and comments ----

    private static Microsoft.UI.Xaml.Media.Brush SecondaryBrush =>
        (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

    /// <summary>The caption, edited in place and saved to Immich when the box loses focus.</summary>
    private UIElement BuildDescription(string assetId, string description)
    {
        var saved = description;
        var box = new TextBox
        {
            Text = description,
            PlaceholderText = T("Добавить описание…"),
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            MaxHeight = 160,
        };
        var status = new TextBlock { FontSize = 11, Foreground = SecondaryBrush, Visibility = Visibility.Collapsed };
        box.LostFocus += async (_, _) =>
        {
            var text = box.Text.Trim();
            if (text == saved)
                return;
            try
            {
                await AppServices.Library.SetDescriptionAsync(assetId, text);
                saved = text;
                status.Text = T("Описание сохранено");
            }
            catch (Exception ex)
            {
                status.Text = T("Не удалось сохранить: ") + ex.Message;
            }
            status.Visibility = Visibility.Visible;
        };
        var panel = new StackPanel { Spacing = 4 };
        panel.Children.Add(box);
        panel.Children.Add(status);
        return panel;
    }

    private async Task LoadCommentsAsync(string assetId, StackPanel panel)
    {
        List<(string Id, string Name)> albums;
        List<PhotoComment> comments;
        try
        {
            (albums, comments) = await AppServices.Library.GetCommentsAsync(assetId);
        }
        catch (Exception)
        {
            (albums, comments) = ([], []);
        }
        if (_detail?.Id != assetId)
            return;

        panel.Children.Clear();
        panel.Children.Add(new TextBlock { Text = comments.Count > 0 ? F("Комментарии ({0})", comments.Count) : T("Комментарии"), FontWeight = FontWeights.SemiBold });
        if (albums.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = T("В Immich комментарии живут в альбомах. Добавьте фото в альбом, чтобы его обсуждать."),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = SecondaryBrush,
            });
            return;
        }

        foreach (var c in comments)
            panel.Children.Add(BuildComment(c, albums.Count > 1));

        // New comment: into the only album, or the chosen one.
        var albumBox = new ComboBox
        {
            ItemsSource = albums.Select(a => a.Name).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Visibility = Ui.Visible(albums.Count > 1),
        };
        var input = new TextBox { PlaceholderText = T("Написать комментарий…"), TextWrapping = TextWrapping.Wrap };
        var send = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, VerticalAlignment = VerticalAlignment.Stretch };
        ToolTipService.SetToolTip(send, T("Отправить"));
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(input);
        Grid.SetColumn(send, 1);
        row.Children.Add(send);

        async Task SendAsync()
        {
            var text = input.Text.Trim();
            if (text.Length == 0)
                return;
            send.IsEnabled = false;
            try
            {
                await AppServices.Library.AddCommentAsync(albums[Math.Max(0, albumBox.SelectedIndex)].Id, assetId, text);
                await LoadCommentsAsync(assetId, panel);
            }
            catch (Exception ex)
            {
                ToolTipService.SetToolTip(send, T("Не удалось отправить: ") + ex.Message);
                send.IsEnabled = true;
            }
        }

        send.Click += async (_, _) => await SendAsync();
        input.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                await SendAsync();
            }
        };
        panel.Children.Add(albumBox);
        panel.Children.Add(row);
    }

    private static UIElement BuildComment(PhotoComment c, bool showAlbum)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new PersonPicture { DisplayName = c.Author, Width = 30, Height = 30, VerticalAlignment = VerticalAlignment.Top });
        var text = new StackPanel { Spacing = 2 };
        var when = c.CreatedAt.ToLocalTime().ToString(c.CreatedAt.Year == DateTime.Now.Year ? "d MMM, HH:mm" : "d MMM yyyy", RuCulture);
        text.Children.Add(new TextBlock
        {
            Text = $"{c.Author} · {when}" + (showAlbum ? " · " + c.AlbumName : ""),
            FontSize = 11, Foreground = SecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock { Text = c.Text, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        return grid;
    }

    private void AddRow(string glyph, string title, string subtitle)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon
        {
            Glyph = glyph,
            FontSize = 18,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"],
        });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, IsTextSelectionEnabled = true });
        if (!string.IsNullOrEmpty(subtitle))
        {
            text.Children.Add(new TextBlock
            {
                Text = subtitle,
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                IsTextSelectionEnabled = true,
            });
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        InfoContent.Children.Add(row);
    }

    private UIElement BuildPeople(List<PersonDto> people)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = T("Люди"), FontWeight = FontWeights.SemiBold });
        var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 78, ItemHeight = 92 };
        foreach (var person in people)
        {
            var picture = new PersonPicture { Width = 52, Height = 52, DisplayName = person.Name };
            _ = LoadFaceAsync(picture, person.Id);
            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(picture);
            cell.Children.Add(new TextBlock
            {
                Text = person.Name,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
            });
            var button = new Button
            {
                Content = cell,
                Padding = new Thickness(2),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(button, T("Все фото: ") + person.Name);
            button.Click += (_, _) => Frame.Navigate(typeof(TimelinePage), TimelineArgs.ForPerson(person.Id, person.Name));
            grid.Children.Add(button);
        }
        panel.Children.Add(grid);
        return panel;
    }

    private static async Task LoadFaceAsync(PersonPicture picture, string personId) =>
        picture.ProfilePicture = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(personId, MediaKind.PersonFace), 104);

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], RuCulture) + s[1..];

    // ---- Favorite ----

    private void Favorite_Click(object sender, RoutedEventArgs e) => ToggleFavorite();

    private async void ToggleFavorite()
    {
        if (_detail is not { } detail)
            return;
        var makeFavorite = !detail.IsFavorite;
        FavoriteIcon.Glyph = makeFavorite ? "" : "";
        try
        {
            // Works offline too: queued and sent when the server is back.
            await AppServices.Library.ApplyAsync(new Core.Library.LibraryOp(Core.Library.LibraryOp.Favorite, [detail.Id], makeFavorite));
            detail.IsFavorite = makeFavorite;
        }
        catch (Exception)
        {
            FavoriteIcon.Glyph = detail.IsFavorite ? "" : "";
        }
    }

    // ---- Rating ----

    private void BuildStars()
    {
        for (var n = 1; n <= 5; n++)
        {
            var stars = n;
            var button = new Button
            {
                Content = new FontIcon { Glyph = "\uE734", FontSize = 15 },
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(3, 6, 3, 6),
                MinWidth = 0,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, F("Оценка {0}", stars));
            ToolTipService.SetToolTip(button, F("Оценка {0} ★ (клавиша {1}; ещё щелчок — снять, 0)", stars, stars));
            button.Click += (_, _) => SetRating(stars == _shownRating ? null : stars, fromKey: false);
            StarsPanel.Children.Add(button);
        }
    }

    private int? _shownRating;

    private void ShowStars(int? rating)
    {
        _shownRating = rating is > 0 ? rating : null;
        var gold = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xFF, 0xD5, 0x4F));
        var white = new SolidColorBrush(Microsoft.UI.Colors.White);
        for (var i = 0; i < StarsPanel.Children.Count; i++)
            if (StarsPanel.Children[i] is Button { Content: FontIcon icon })
            {
                var on = i < (_shownRating ?? 0);
                icon.Glyph = on ? "\uE735" : "\uE734";
                icon.Foreground = on ? gold : white;
            }
        // Videos can be rated in Immich too; a trashed photo cannot be changed.
        StarsPanel.Visibility = Ui.Collapsed(_detail?.IsTrashed == true);
    }

    private async void SetRating(int? rating, bool fromKey)
    {
        if (_ids.Count == 0 || IsCropping || IsEnhancing || _detail is not { IsTrashed: false } detail)
            return;
        var before = detail.ExifInfo?.Rating;
        if (fromKey && rating == (before is > 0 ? before : null))
            return;
        ShowStars(rating);
        try
        {
            // Works offline too: queued and sent when the server is back.
            await AppServices.Library.ApplyAsync(new Core.Library.LibraryOp(Core.Library.LibraryOp.Rating, [detail.Id], Value: rating?.ToString()));
            if (detail.ExifInfo is { } exif)
                exif.Rating = rating;
            if (s_infoOpen && _detail == detail)
                RenderInfo(detail);
            PhotoClipboard.Toast(XamlRoot, rating is { } r ? F("Оценка {0}", Ratings.Stars(r)) : T("Оценка снята"), 1600);
        }
        catch (Exception ex)
        {
            if (_detail == detail)
                ShowStars(before);
            PhotoClipboard.Toast(XamlRoot, T("Не удалось поставить оценку: ") + ex.Message, 4000);
        }
    }

    // ---- Trash ----

    private (string Id, int Index)? _trashed;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _trashBarTimer;

    private void Trash_Click(object sender, RoutedEventArgs e) => TrashCurrent();

    /// <summary>
    /// The shown photo goes to the Immich trash (no question: "Отменить" brings it back) and the next one opens.
    /// Works offline too: queued and sent when the server is back.
    /// </summary>
    private async void TrashCurrent()
    {
        if (_ids.Count == 0 || IsCropping || IsEnhancing || _detail?.IsTrashed == true)
            return;
        var id = _ids[_index];
        StopVideo();
        try
        {
            await AppServices.Library.ApplyAsync(new LibraryOp(LibraryOp.Trash, [id]));
        }
        catch (Exception ex)
        {
            ShowEditMessage(InfoBarSeverity.Error, T("Не получилось переместить в корзину: ") + ex.Message);
            return;
        }
        var index = _ids.ToList().IndexOf(id);
        if (index < 0)
            return;
        _ids = _ids.Where((_, i) => i != index).ToList();
        _trashed = (id, index);

        EditBar.IsOpen = false;
        TrashBar.Message = AppServices.Connection.Client is null
            ? T("Фото в корзине (отправится на сервер при подключении)")
            : T("Фото в корзине");
        TrashBar.IsOpen = true;
        _trashBarTimer ??= CreateTrashBarTimer();
        _trashBarTimer.Stop();
        _trashBarTimer.Start();

        if (_ids.Count == 0)
        {
            GoBack();
            return;
        }
        await ShowAsync(Math.Min(index, _ids.Count - 1));
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateTrashBarTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(8);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => TrashBar.IsOpen = false;
        return timer;
    }

    private void UndoTrash_Click(object sender, RoutedEventArgs e) => UndoTrash();

    private async void UndoTrash()
    {
        if (_trashed is not { } trashed || IsCropping || IsEnhancing)
            return;
        _trashed = null;
        TrashBar.IsOpen = false;
        try
        {
            await AppServices.Library.ApplyAsync(new LibraryOp(LibraryOp.Restore, [trashed.Id]));
        }
        catch (Exception ex)
        {
            ShowEditMessage(InfoBarSeverity.Error, T("Не получилось вернуть фото: ") + ex.Message);
            return;
        }
        var ids = _ids.ToList();
        var at = Math.Min(trashed.Index, ids.Count);
        ids.Insert(at, trashed.Id);
        _ids = ids;
        await ShowAsync(at);
        Focus(FocusState.Programmatic);
    }

    // ---- Navigation ----

    private void Step(int delta)
    {
        if (IsCropping || IsEnhancing)
            return;
        var target = _index + delta;
        if (target >= 0 && target < _ids.Count)
            _ = ShowAsync(target);
    }

    private void GoBack()
    {
        if (IsCropping)
        {
            CloseCrop();
            return;
        }
        if (IsEnhancing)
        {
            if (!_editing)
                CloseEnhance();
            return;
        }
        if (Frame.CanGoBack)
            Frame.GoBack();
    }

    // ---- Video and Live Photos ----

    private bool _liveOnly;

    /// <summary>A video gets the play button and its length; a Live Photo gets the LIVE button.</summary>
    private void ShowVideoControls(AssetDetailDto detail)
    {
        var isVideo = detail.Type == "VIDEO";
        PlayOverlay.Visibility = Ui.Visible(isVideo && Video.Visibility != Visibility.Visible);
        DurationText.Text = FormatDuration(detail.Duration);
        DurationText.Visibility = Ui.Visible(DurationText.Text.Length > 0);
        LiveButton.Visibility = Ui.Visible(!isVideo && detail.LivePhotoVideoId is not null);
    }

    /// <summary>Milliseconds → "0:12" or "1:02:03".</summary>
    private static string FormatDuration(long? milliseconds)
    {
        if (milliseconds is not > 0)
            return "";
        var t = TimeSpan.FromMilliseconds(milliseconds.Value);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private void Play_Click(object sender, RoutedEventArgs e) => PlayVideo(_ids[_index], liveOnly: false);

    private void Live_Click(object sender, RoutedEventArgs e)
    {
        if (_detail?.LivePhotoVideoId is { } live)
            PlayVideo(live, liveOnly: true);
    }

    /// <summary>Space: play a video, pause or resume it.</summary>
    private void ToggleVideo()
    {
        if (Video.Visibility == Visibility.Visible && Video.MediaPlayer is { } player)
        {
            if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause();
            else player.Play();
        }
        else if (_detail?.Type == "VIDEO")
        {
            PlayVideo(_ids[_index], liveOnly: false);
        }
        else if (_detail?.LivePhotoVideoId is { } live)
        {
            PlayVideo(live, liveOnly: true);
        }
    }

    private void PlayVideo(string videoId, bool liveOnly)
    {
        if (AppServices.Connection.Client is null)
        {
            ShowEditMessage(InfoBarSeverity.Informational, Core.Demo.DemoMode.IsOn
                ? T("В демо-режиме видео не проигрывается.")
                : T("Видео можно смотреть только при подключении к серверу: в кэше хранятся лишь превью."));
            return;
        }
        _liveOnly = liveOnly;
        PlayOverlay.Visibility = Visibility.Collapsed;
        Video.AreTransportControlsEnabled = !liveOnly;
        Video.Source = Windows.Media.Core.MediaSource.CreateFromUri(AppServices.Videos.UrlFor(videoId));
        Video.Visibility = Visibility.Visible;
        if (Video.MediaPlayer is { } player)
        {
            player.MediaEnded -= Player_MediaEnded;
            player.MediaEnded += Player_MediaEnded;
            player.MediaFailed -= Player_MediaFailed;
            player.MediaFailed += Player_MediaFailed;
        }
    }

    private void Player_MediaEnded(Windows.Media.Playback.MediaPlayer sender, object args)
    {
        // A Live Photo moves once and turns back into the photo.
        if (_liveOnly)
            DispatcherQueue.TryEnqueue(StopVideo);
    }

    private void Player_MediaFailed(Windows.Media.Playback.MediaPlayer sender, Windows.Media.Playback.MediaPlayerFailedEventArgs args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            StopVideo();
            ShowEditMessage(InfoBarSeverity.Warning, T("Не удалось проиграть видео: ") + args.ErrorMessage);
        });

    private void StopVideo()
    {
        if (Video.MediaPlayer is { } player)
            player.Pause();
        Video.Source = null;
        Video.Visibility = Visibility.Collapsed;
        if (_detail?.Type == "VIDEO")
            PlayOverlay.Visibility = Visibility.Visible;
        else
            PlayOverlay.Visibility = Visibility.Collapsed;
    }

    // ---- Enhancement (a new, improved copy of the photo) ----

    private PixelImage? _enhanceBase;
    private Controls.EnhanceControls? _enhanceControls;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _enhanceTimer;
    private ImageSource? _enhanceOriginalSource, _enhanceResultSource;
    private int _enhanceVersion;
    private string? _enhanceId;
    private CancellationTokenSource? _enhanceSession;
    private FaceCropSource? _enhanceFaces;
    private NormRect? _enhanceCrop;

    private bool IsEnhancing => EnhanceLayer.Visibility == Visibility.Visible;

    private void Enhance_Click(object sender, RoutedEventArgs e) => _ = OpenEnhanceAsync();

    private async Task OpenEnhanceAsync()
    {
        if (_editing || IsCropping || IsEnhancing || _ids.Count == 0)
            return;
        if (_detail?.Type == "VIDEO")
        {
            ShowEditMessage(InfoBarSeverity.Informational, T("Видео улучшать нельзя."));
            return;
        }
        var id = _enhanceId = _ids[_index];
        var session = _enhanceSession = new CancellationTokenSource();
        EnhanceLayer.Visibility = Visibility.Visible;
        EnhanceBusy.IsActive = true;
        EnhanceStatus.Text = "";
        EnhanceSaveButton.IsEnabled = EnhanceCompareButton.IsEnabled = EnhanceCropBox.IsEnabled = false;
        EnhanceCropBox.SelectedIndex = 0;
        try
        {
            var source = await EnhanceService.LoadPreviewAsync(id)
                ?? throw new InvalidOperationException(T("Предпросмотр недоступен."));
            if (session != _enhanceSession)
                return;
            var original = await ImagePreview.ToImageSourceAsync(source);
            var correction = await Task.Run(() => PhotoEnhancer.SuggestCorrection(source));
            if (session != _enhanceSession)
                return;

            _enhanceBase = source;
            _enhanceOriginalSource = original;
            _enhanceTimer ??= CreateEnhanceTimer();
            _enhanceControls = new EnhanceControls(correction, _ => QueueEnhanceRender(), correction);
            EnhanceControlsHost.Child = _enhanceControls.View;
            EnhanceCropBox.IsEnabled = EnhanceCompareButton.IsEnabled = true;
            EnhanceCompareButton.Focus(FocusState.Programmatic);
            UpdateEnhanceComparison();
            await RenderEnhanceAsync();
        }
        catch (Exception ex)
        {
            if (session != _enhanceSession)
                return;
            CloseEnhance();
            ShowEditMessage(InfoBarSeverity.Warning, T("Не удалось загрузить фото для улучшения. ") + ex.Message);
        }
    }

    private async void EnhanceCrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_enhanceBase is not { } image || _enhanceId is not { } id || _enhanceSession is not { } session)
            return;

        _enhanceCrop = null;
        SetEnhanceCropStatus("");
        var ratio = EnhanceCropBox.SelectedIndex switch { 1 => 4.0 / 5, 2 => 1.0, _ => 0 };
        if (ratio > 0)
        {
            if (_enhanceFaces is null)
            {
                EnhanceCropBox.IsEnabled = EnhanceSaveButton.IsEnabled = false;
                SetEnhanceCropStatus(T("Загружаем данные о лицах…"));
                try
                {
                    var faces = await EnhanceService.LoadFaceCropSourceAsync(id, session.Token);
                    if (session != _enhanceSession)
                        return;
                    _enhanceFaces = faces;
                }
                catch (Exception ex)
                {
                    if (session == _enhanceSession)
                        SetEnhanceCropStatus(ex is InvalidOperationException ? ex.Message : T("Не удалось получить данные о лицах из Immich."));
                }
                finally
                {
                    if (session == _enhanceSession)
                        EnhanceCropBox.IsEnabled = true;
                }
                if (session != _enhanceSession)
                    return;
            }

            if (_enhanceFaces is { } source)
            {
                if (source.Faces.Count == 0)
                    SetEnhanceCropStatus(T("На фото нет лиц, обнаруженных Immich. Доступна коррекция света и цвета."));
                else if (Math.Abs(source.DisplayAspect / (image.Width / (double)image.Height) - 1) > 0.02)
                    SetEnhanceCropStatus(T("Размер предпросмотра не совпадает с текущими правками в Immich. Доступна коррекция света и цвета."));
                else if (FaceCrop.Suggest(source.Faces, source.DisplayAspect, ratio) is not { } crop)
                    SetEnhanceCropStatus(T("Все лица не помещаются в этот формат. Выберите другие пропорции."));
                else if (crop.IsFull)
                    SetEnhanceCropStatus(T("У фото уже такие пропорции."));
                else
                {
                    _enhanceCrop = crop;
                    SetEnhanceCropStatus("");
                }
            }
        }

        QueueEnhanceRender();
    }

    private void SetEnhanceCropStatus(string message)
    {
        EnhanceCropStatus.Text = message;
        EnhanceCropStatus.Visibility = Ui.Visible(message.Length != 0);
    }

    private void QueueEnhanceRender()
    {
        _enhanceVersion++;
        EnhanceSaveButton.IsEnabled = false;
        EnhanceStatus.Text = "";
        _enhanceTimer?.Stop();
        _enhanceTimer?.Start();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer CreateEnhanceTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(120);
        timer.IsRepeating = false;
        timer.Tick += async (_, _) => await RenderEnhanceAsync();
        return timer;
    }

    private async Task RenderEnhanceAsync()
    {
        if (_editing || _enhanceBase is not { } source || _enhanceControls is null)
            return;
        var version = ++_enhanceVersion;
        var settings = _enhanceControls.Value;
        var crop = _enhanceCrop;
        EnhanceBusy.IsActive = true;
        try
        {
            var result = await Task.Run(() => PhotoEnhancer.Apply(source, settings, crop));
            if (version != _enhanceVersion)
                return;
            var rendered = await ImagePreview.ToImageSourceAsync(result);
            if (version != _enhanceVersion)
                return;

            _enhanceResultSource = rendered;
            UpdateEnhanceComparison();
            EnhanceSaveButton.IsEnabled = EnhanceCropBox.IsEnabled && (!settings.IsIdentity || crop is not null);
        }
        catch (Exception ex)
        {
            if (version == _enhanceVersion)
                EnhanceStatus.Text = T("Не удалось показать результат. ") + ex.Message;
        }
        finally
        {
            if (version == _enhanceVersion)
                EnhanceBusy.IsActive = false;
        }
    }

    private void EnhanceCompare_Click(object sender, RoutedEventArgs e) => UpdateEnhanceComparison();

    private void UpdateEnhanceComparison()
    {
        var showOriginal = EnhanceCompareButton.IsChecked == true || _enhanceResultSource is null;
        EnhanceImage.Source = showOriginal ? _enhanceOriginalSource : _enhanceResultSource;
        EnhanceCompareLabel.Text = showOriginal ? T("До") : T("После");
        EnhanceCompareBadge.Visibility = Visibility.Visible;
    }

    private void EnhanceCancel_Click(object sender, RoutedEventArgs e) => CloseEnhance();

    private void CloseEnhance()
    {
        _enhanceVersion++;
        _enhanceSession?.Cancel();
        _enhanceSession?.Dispose();
        _enhanceSession = null;
        _enhanceTimer?.Stop();
        EnhanceLayer.Visibility = Visibility.Collapsed;
        EnhanceImage.Source = null;
        EnhanceCompareButton.IsChecked = false;
        EnhanceCompareBadge.Visibility = Visibility.Collapsed;
        EnhanceBusy.IsActive = false;
        EnhanceControlsHost.Child = null;
        SetEnhanceCropStatus("");
        _enhanceId = null;
        _enhanceControls = null;
        _enhanceFaces = null;
        _enhanceCrop = null;
        _enhanceBase = null;
        _enhanceOriginalSource = _enhanceResultSource = null;
        Focus(FocusState.Programmatic);
    }

    private async void EnhanceSave_Click(object sender, RoutedEventArgs e)
    {
        if (_editing || !EnhanceSaveButton.IsEnabled || _enhanceId is not { } id || _enhanceControls is null)
            return;
        var settings = _enhanceControls.Value;
        var crop = _enhanceCrop;
        if (Core.Demo.DemoMode.IsOn)
        {
            EnhanceStatus.Text = T("Это демо-режим: здесь ничего не сохраняется. С вашей библиотекой улучшенная копия уйдёт в Immich.");
            return;
        }

        var session = _enhanceSession;
        _editing = true;
        EnhanceSaveButton.IsEnabled = EnhanceCancelButton.IsEnabled = EnhanceSettingsScroll.IsEnabled = false;
        EnhanceBusy.IsActive = true;
        try
        {
            var (_, message) = await EnhanceService.SaveCopyAsync(id, settings, crop, crop is null ? null : _enhanceFaces,
                new Progress<string>(text => { if (session == _enhanceSession) EnhanceStatus.Text = text; }));
            if (session != _enhanceSession)
                return;
            CloseEnhance();
            ShowEditMessage(InfoBarSeverity.Success, message);
        }
        catch (Exception ex)
        {
            if (session == _enhanceSession)
            {
                EnhanceStatus.Text = T("Не удалось сохранить копию. ") + ex.Message;
                EnhanceSaveButton.IsEnabled = true;
                EnhanceBusy.IsActive = false;
            }
        }
        finally
        {
            EnhanceCancelButton.IsEnabled = EnhanceSettingsScroll.IsEnabled = true;
            _editing = false;
        }
    }

    // ---- Rotate & crop (Immich non-destructive edits) ----

    private static readonly (string Label, double? Ratio)[] AspectPresets =
    [
        (T("Свободно"), null), (T("Как у фото"), -1), ("1:1", 1), ("4:3", 4.0 / 3), ("3:2", 3.0 / 2), ("16:9", 16.0 / 9),
        ("3:4", 3.0 / 4), ("2:3", 2.0 / 3), ("9:16", 9.0 / 16),
    ];

    private bool _editing;
    private string? _cropId;
    private Core.Editing.EditState? _cropState;
    private int _cropWidth, _cropHeight;       // original pixels
    private int _cropShownWidth = 1, _cropShownHeight = 1;  // rotated preview pixels
    private double? _cropAspect;

    private bool IsCropping => CropLayer.Visibility == Visibility.Visible;

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => _ = RotateAsync(-90);

    private void RotateRight_Click(object sender, RoutedEventArgs e) => _ = RotateAsync(90);

    private void Crop_Click(object sender, RoutedEventArgs e) => _ = OpenCropAsync();

    private async Task RotateAsync(int degrees)
    {
        if (_editing || IsCropping || IsEnhancing || _ids.Count == 0)
            return;
        if (!EditService.IsAvailable)
        {
            ShowEditMessage(InfoBarSeverity.Warning, T("Поворот работает только при подключении к серверу."));
            return;
        }

        _editing = true;
        var id = _ids[_index];
        // Turn the picture on screen right away; the server's re-rendered preview replaces it shortly.
        PhotoTransform.Rotation += degrees;
        FitRotatedPhoto();
        try
        {
            await EditService.RotateAsync(id, degrees);
            ShowEditMessage(InfoBarSeverity.Informational, T("Повёрнуто. Оригинал на сервере не изменён — Immich показывает фото повёрнутым везде."));
        }
        catch (Exception ex)
        {
            PhotoTransform.Rotation -= degrees;
            FitRotatedPhoto();
            ShowEditMessage(InfoBarSeverity.Error, T("Не удалось повернуть: ") + ex.Message);
        }
        finally
        {
            _editing = false;
        }
    }

    /// <summary>Scales the on-screen photo so that a 90°-turned image still fits the viewport.</summary>
    private void FitRotatedPhoto()
    {
        var quarterTurns = ((int)Math.Round(PhotoTransform.Rotation / 90) % 4 + 4) % 4;
        double scale = 1;
        if (quarterTurns % 2 == 1 && Photo.ActualWidth > 0 && Photo.ActualHeight > 0)
            scale = Math.Min(Scroller.ActualWidth / Photo.ActualHeight, Scroller.ActualHeight / Photo.ActualWidth);
        PhotoTransform.ScaleX = PhotoTransform.ScaleY = scale;
    }

    private void ResetPhotoTransform()
    {
        PhotoTransform.Rotation = 0;
        PhotoTransform.ScaleX = PhotoTransform.ScaleY = 1;
    }

    /// <summary>Fresh server renders of an edited photo are in the cache: show them.</summary>
    private async void OnAssetEdited(string id)
    {
        if (_ids.Count == 0 || _ids[_index] != id)
            return;
        var preview = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Preview));
        if (preview is null || _ids[_index] != id)
            return;
        Photo.Source = preview;
        ResetPhotoTransform();
        EditBar.IsOpen = false;
    }

    private async Task OpenCropAsync()
    {
        if (_editing || IsCropping || IsEnhancing || _ids.Count == 0)
            return;
        if (!EditService.IsAvailable)
        {
            ShowEditMessage(InfoBarSeverity.Warning, T("Обрезка работает только при подключении к серверу."));
            return;
        }

        _editing = true;
        CropLayer.Visibility = Visibility.Visible;
        CropBusy.IsActive = true;
        CropApplyButton.IsEnabled = false;
        try
        {
            var id = _cropId = _ids[_index];
            var (state, width, height) = await EditService.GetStateAsync(id);
            if (state.HasUnsupported)
                throw new InvalidOperationException(T("у фото есть правки из веб-интерфейса Immich (отражение), которые PhotoDesk не умеет менять."));
            // The editor shows the whole (uncropped) photo with the current rotation.
            var shown = await ImageLoader.FromBytesRotatedAsync(await AppServices.Media.GetAsync(id, MediaKind.PreviewUnedited), state.Angle)
                        ?? throw new InvalidOperationException(T("не удалось загрузить фото."));

            _cropState = state;
            _cropWidth = width;
            _cropHeight = height;
            (_cropShownWidth, _cropShownHeight) = (shown.Width, shown.Height);
            Cropper.SetImage(shown.Image, shown.Width, shown.Height);
            Cropper.Selection = Core.Editing.EditMath.ToRotated(state.Crop ?? Core.Editing.NormRect.Full, state.Angle);

            if (AspectBox.Items.Count == 0)
                foreach (var (label, _) in AspectPresets) AspectBox.Items.Add(label);
            _cropAspect = null;
            AspectBox.SelectedIndex = 0;
            CropApplyButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            CloseCrop();
            ShowEditMessage(InfoBarSeverity.Error, T("Не удалось открыть обрезку: ") + ex.Message);
        }
        finally
        {
            CropBusy.IsActive = false;
            _editing = false;
        }
    }

    private void AspectBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AspectBox.SelectedIndex < 0)
            return;
        var ratio = AspectPresets[AspectBox.SelectedIndex].Ratio;
        _cropAspect = ratio == -1 ? (double)_cropShownWidth / _cropShownHeight : ratio;
        Cropper.SetAspect(_cropAspect);
    }

    private void CropRotate_Click(object sender, RoutedEventArgs e)
    {
        if (_cropAspect is { } a)
        {
            _cropAspect = 1 / a;
            Cropper.SetAspect(_cropAspect);
        }
    }

    private void CropReset_Click(object sender, RoutedEventArgs e)
    {
        AspectBox.SelectedIndex = 0;
        Cropper.Selection = Core.Editing.NormRect.Full;
    }

    private void CropCancel_Click(object sender, RoutedEventArgs e) => CloseCrop();

    private void CropApply_Click(object sender, RoutedEventArgs e) => _ = ApplyCropAsync();

    private async Task ApplyCropAsync()
    {
        if (_cropId is not { } id || _cropState is not { } state || _editing)
            return;
        _editing = true;
        CropApplyButton.IsEnabled = false;
        CropBusy.IsActive = true;
        try
        {
            var selection = Cropper.Selection;
            var crop = selection.IsFull ? (Core.Editing.NormRect?)null : Core.Editing.EditMath.FromRotated(selection, state.Angle);
            await EditService.SetCropAsync(id, state, crop, _cropWidth, _cropHeight);
            CloseCrop();
            ShowEditMessage(InfoBarSeverity.Informational,
                crop is null ? T("Обрезка снята. Обновляем превью…") : T("Обрезано. Оригинал на сервере не изменён. Обновляем превью…"));
        }
        catch (Exception ex)
        {
            ShowEditMessage(InfoBarSeverity.Error, T("Не удалось сохранить обрезку: ") + ex.Message);
            CropApplyButton.IsEnabled = true;
        }
        finally
        {
            CropBusy.IsActive = false;
            _editing = false;
        }
    }

    private void CloseCrop()
    {
        CropLayer.Visibility = Visibility.Collapsed;
        _cropId = null;
        _cropState = null;
        Focus(FocusState.Programmatic);
    }

    private void ShowEditMessage(InfoBarSeverity severity, string message)
    {
        EditBar.Severity = severity;
        EditBar.Message = message;
        EditBar.IsOpen = true;
    }

    // Mouse "back" side button (and Alt+←) closes an editor layer or the viewer, "forward" goes to the next photo.
    public bool TryGoBack()
    {
        GoBack();
        return true;
    }

    public bool TryGoForward()
    {
        Step(1);
        return true;
    }

    private void Scroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Pin the image host to the viewport so the photo fits the screen at zoom 1.
        ImageHost.Width = e.NewSize.Width;
        ImageHost.Height = e.NewSize.Height;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    private void Prev_Click(object sender, RoutedEventArgs e) => Step(-1);

    private void Next_Click(object sender, RoutedEventArgs e) => Step(1);
}
