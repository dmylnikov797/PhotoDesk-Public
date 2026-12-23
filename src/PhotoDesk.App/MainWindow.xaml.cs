using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Services;
using PhotoDesk.ViewModels;
using PhotoDesk.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk;

public sealed partial class MainWindow : Window
{
    private bool _syncingSelection;

    public MainWindow()
    {
        InitializeComponent();
        Root.Language = Core.Lang.Culture.Name;

        // Mica on Windows 11, acrylic on Windows 10.
        SystemBackdrop = MicaController.IsSupported() ? new MicaBackdrop() : new DesktopAcrylicBackdrop();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        RestorePlacement();

        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        AppWindow.SetIcon(Path.Combine(assets, "AppIcon.ico"));
        TitleLogo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(assets, "AppIcon.png")));

        AppServices.Connection.Changed += (_, _) => DispatcherQueue.TryEnqueue(UpdateStatus);
        AppServices.Library.StatusChanged += UpdateStatus;
        AppServices.Upload.Updated += UpdateStatus;
        Nav.Loaded += (_, _) => RefreshSavedSearches();
        AppServices.Library.LibraryChanged += () => _ = LoadSidebarAlbumsAsync();
        Root.Loaded += Root_Loaded;
        Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(Root_PointerPressed), true);
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        AddNavigationShortcut(Windows.System.VirtualKey.Left, GoBack);
        AddNavigationShortcut(Windows.System.VirtualKey.Right, GoForward);
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange)
                RememberNormalBounds();
        };
        Closed += (_, _) =>
        {
            SavePlacement();
            ExitProcess();
        };
    }

    // ---- Window size and position, kept between runs ----

    private RectInt32? _normalBounds;

    private bool IsMaximized =>
        AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Maximized };

    private bool IsMinimized =>
        AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };

    /// <summary>The bounds to come back to: those of the window as last seen neither maximized nor minimized.</summary>
    private void RememberNormalBounds()
    {
        if (!IsMaximized && !IsMinimized)
            _normalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
    }

    /// <summary>
    /// Opens the window where it was last closed. A place no longer on any screen (a monitor unplugged, the resolution
    /// changed) falls back to the default size; the demo always uses the default, for even screenshots.
    /// </summary>
    private void RestorePlacement()
    {
        // Settings are read in full once the window has loaded; the window's place is needed before it is shown.
        var saved = Core.Demo.DemoMode.IsOn ? null : AppServices.Settings.Load().Window;
        var bounds = saved is { Width: >= 400, Height: >= 300 } ? new RectInt32(saved.X, saved.Y, saved.Width, saved.Height) : (RectInt32?)null;
        if (bounds is { } b && Microsoft.UI.Windowing.DisplayArea.GetFromRect(b, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest) is { } area
            && Overlaps(b, area.OuterBounds))
        {
            // At least the title bar must be reachable on that screen.
            var work = area.WorkArea;
            var x = Math.Clamp(b.X, work.X - b.Width + 120, work.X + work.Width - 120);
            var y = Math.Clamp(b.Y, work.Y, work.Y + work.Height - 60);
            AppWindow.MoveAndResize(new RectInt32(x, y, Math.Min(b.Width, work.Width), Math.Min(b.Height, work.Height)));
        }
        else
            AppWindow.Resize(new SizeInt32(1440, 920));
        RememberNormalBounds();
        if (saved?.Maximized == true && bounds is not null && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.Maximize();
    }

    private static bool Overlaps(RectInt32 a, RectInt32 b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

    private void SavePlacement()
    {
        if (Core.Demo.DemoMode.IsOn)
            return;
        RememberNormalBounds();
        if (_normalBounds is not { } b)
            return;
        try
        {
            AppServices.Settings.Current.Window = new Core.Settings.WindowPlacement(b.X, b.Y, b.Width, b.Height, IsMaximized);
            AppServices.Settings.Save();
        }
        catch (Exception)
        {
            // The window still closes; it opens at the default size next time.
        }
    }

    private bool _closeConfirmed;

    private async void AppWindow_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        var upload = AppServices.Upload.IsRunning;
        if (_closeConfirmed || !upload || Root.XamlRoot is null)
            return;

        args.Cancel = true;
        var what = T("Идёт загрузка фото в Immich");
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = T("Прервать и выйти?"),
            Content = what + T(". Если закрыть PhotoDesk сейчас, работа остановится и продолжится с того же места при следующем запуске."),
            PrimaryButtonText = T("Прервать и выйти"),
            CloseButtonText = T("Продолжить работу"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        AppServices.Upload.Stop();
        _closeConfirmed = true;
        Close();
    }

    /// <summary>
    /// Background workers (sync, prefetch, video proxy) must not keep a windowless process alive:
    /// give them a moment to notice the cancellation, then end the process.
    /// </summary>
    private static void ExitProcess()
    {
        try
        {
            AppServices.Upload.Stop();
            AppServices.Library.CancelPrefetch();
        }
        catch (Exception)
        {
            // Exiting anyway.
        }
        Task.Run(async () =>
        {
            await Task.Delay(1500);
            Environment.Exit(0);
        });
    }

    public void Navigate(Type page, object? parameter = null) => ContentFrame.Navigate(page, parameter);

    // ---- Notices from background work ----

    private string? _noticeAlbumId;
    private DispatcherQueueTimer? _noticeTimer;

    private void ShowNotice(string message, InfoBarSeverity severity, string? albumId = null)
    {
        NoticeBar.Title = "";
        NoticeBar.Message = message;
        NoticeBar.Severity = severity;
        _noticeAlbumId = albumId;
        NoticeAction.Visibility = Ui.Visible(albumId is not null);
        NoticeBar.IsOpen = true;
        _noticeTimer ??= CreateNoticeTimer();
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private DispatcherQueueTimer CreateNoticeTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(8);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => NoticeBar.IsOpen = false;
        return timer;
    }

    private async void NoticeAction_Click(object sender, RoutedEventArgs e)
    {
        NoticeBar.IsOpen = false;
        if (_noticeAlbumId is not { } id)
            return;
        var album = (await AppServices.Library.GetAlbumsAsync()).FirstOrDefault(a => a.Id == id);
        if (album is not null)
            Navigate(typeof(TimelinePage), TimelineArgs.ForAlbum(album));
    }

    // ---- Back / forward: mouse side buttons and Alt+←/→ anywhere in the window ----

    /// <summary>One step back: an inner step of the page first (an editor layer), else the previous page.</summary>
    public void GoBack()
    {
        if (ContentFrame.Content is IBackHandler page && page.TryGoBack())
            return;
        if (ContentFrame.CanGoBack)
            ContentFrame.GoBack();
    }

    public void GoForward()
    {
        if (ContentFrame.Content is IBackHandler page && page.TryGoForward())
            return;
        if (ContentFrame.CanGoForward)
            ContentFrame.GoForward();
    }

    // handledEventsToo: buttons, lists and the photo grid mark presses as handled, the side buttons must still work over them.
    private void Root_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(Root).Properties;
        if (props.IsXButton1Pressed)
            GoBack();
        else if (props.IsXButton2Pressed)
            GoForward();
        else
            return;
        e.Handled = true;
    }

    private void AddNavigationShortcut(Windows.System.VirtualKey key, Action action)
    {
        var accelerator = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
        accelerator.Invoked += (_, e) =>
        {
            action();
            e.Handled = true;
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    /// <summary>Light, dark or as in Windows ("system"); the caption buttons follow, since the title bar is custom.</summary>
    public void ApplyTheme(string theme)
    {
        Root.RequestedTheme = theme switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x20, 255, 255, 255) : ColorHelper.FromArgb(0x18, 0, 0, 0);
        bar.ButtonPressedForegroundColor = dark ? Colors.White : Colors.Black;
        bar.ButtonPressedBackgroundColor = dark ? ColorHelper.FromArgb(0x30, 255, 255, 255) : ColorHelper.FromArgb(0x28, 0, 0, 0);
        bar.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(0x80, 255, 255, 255) : ColorHelper.FromArgb(0x80, 0, 0, 0);
    }

    /// <summary>Hides the navigation pane for the full-screen viewer.</summary>
    public void SetImmersive(bool immersive) => Nav.IsPaneVisible = !immersive;

    /// <returns>null when connected, otherwise a user-facing error.</returns>
    public async Task<string?> ConnectAsync()
    {
        var store = AppServices.Settings;
        StatusText.Text = T("Подключение…");
        StatusDot.Fill = new SolidColorBrush(Colors.Orange);
        var error = await AppServices.Connection.ConnectAsync(store.Current, store.GetCredentials());
        if (error is null && AppServices.Connection.User is { } user)
        {
            if (store.Current.LastUserId != user.Id)
            {
                store.Current.LastUserId = user.Id;
                store.Save();
            }
            AppServices.Library.OpenForUser(user.Id);
            await LoadSidebarAlbumsAsync();
        }
        UpdateStatus();
        return error;
    }

    private async void Root_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateTitleBarRegions();

        var settings = AppServices.Settings.Load();
        ApplyTheme(settings.Theme);
        Root.ActualThemeChanged += (_, _) => ApplyTheme(AppServices.Settings.Current.Theme);
        Ratings.Start();
        // The last user's library opens even without the server: that is the offline mode.
        if (settings.LastUserId is { } lastUser)
            AppServices.Library.OpenForUser(lastUser);
        AppServices.Library.Start(DispatcherQueue);
        AppServices.Upload.Start(DispatcherQueue);
        _ = AppServices.Library.EnforcePreviewLimitAsync();

        if (Core.Demo.DemoMode.IsOn)
        {
            await StartDemoAsync();
            return;
        }

        var configured = !AppServices.Settings.GetCredentials().IsEmpty
            && (!string.IsNullOrWhiteSpace(settings.LocalUrl) || !string.IsNullOrWhiteSpace(settings.ExternalUrl));
        if (!configured)
        {
            UpdateStatus();
            ShowWelcome();
            return;
        }

        var error = await ConnectAsync();
        if (error is not null && !AppServices.Library.HasData)
        {
            Navigate(typeof(SettingsPage));
            return;
        }
        await LoadSidebarAlbumsAsync();
        Navigate(typeof(HomePage));
        if (error is null)
            await AppServices.Library.SyncNowAsync();
    }

    /// <summary>First run (or signed out): the welcome page with sign-in, without the menu.</summary>
    public void ShowWelcome()
    {
        Nav.IsPaneVisible = false;
        SearchBox.Visibility = Visibility.Collapsed;
        Navigate(typeof(WelcomePage));
    }

    /// <summary>Signed in from the welcome page: the menu comes back and the home page opens.</summary>
    public async Task FinishWelcomeAsync()
    {
        Nav.IsPaneVisible = true;
        SearchBox.Visibility = Visibility.Visible;
        await LoadSidebarAlbumsAsync();
        Navigate(typeof(HomePage));
        ContentFrame.BackStack.Clear();
    }

    /// <summary>Demo mode: the made-up library and user, no server; optionally straight to one page.</summary>
    private async Task StartDemoAsync()
    {
        Title = T("PhotoDesk (демо)");
        AppServices.Library.OpenForUser(Core.Demo.DemoMode.UserId);
        AppServices.Connection.UseDemo();
        UpdateStatus();
        await LoadSidebarAlbumsAsync();

        switch (Core.Demo.DemoMode.StartPage)
        {
            case "photos": Navigate(typeof(TimelinePage), TimelineArgs.AllPhotos); break;
            case "search": Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter())); break;
            case "map": Navigate(typeof(MapPage)); break;
            case "albums": Navigate(typeof(AlbumsPage)); break;
            case "birthdays": Navigate(typeof(BirthdaysPage)); break;
            case "settings": Navigate(typeof(SettingsPage)); break;
            case "people": Navigate(typeof(PeoplePage)); break;
            case "desk" or "desk-picture":
                var memories = await AppServices.Library.GetOnThisDayAsync(DateOnly.FromDateTime(DateTime.Now));
                var years = memories.Where(m => m.Assets.Count > 0 && m.Data?.Year is not null)
                    .Select(m => (m.Data!.Year!.Value, (IReadOnlyList<string>)m.Assets.Select(a => a.Id).ToList())).ToList();
                Navigate(typeof(DeskPage), new DeskArgs(years, 0, Core.Demo.DemoMode.StartPage == "desk-picture"));
                break;
            case "upload":
                Navigate(typeof(UploadPage));
                _ = AppServices.Upload.RunAsync();
                break;
            case "cull" or "viewer" or "crop" or "enhance":
                var ids = (await AppServices.Library.QueryTimelineAsync(TimelineQuery.AllPhotos)).Select(a => a.Id).ToList();
                if (Core.Demo.DemoMode.StartPage == "cull")
                    Navigate(typeof(CullPage), new CullArgs(ids.Take(40).ToList(), T("Фото")));
                else
                {
                    // The demo data marks a photo with a caption and comments to open on.
                    var showcase = Path.Combine(Core.Settings.SettingsStore.DataDir, "demo-showcase.txt");
                    var index = File.Exists(showcase) ? ids.IndexOf(File.ReadAllText(showcase).Trim()) : -1;
                    Navigate(typeof(ViewerPage), new ViewerArgs(ids, Math.Max(0, index)));
                }
                break;
            default: Navigate(typeof(HomePage)); break;
        }
    }

    // ---- Title bar ----

    private void TitleBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarRegions();

    /// <summary>Reserves space for the caption buttons and lets clicks reach the search box.</summary>
    private void UpdateTitleBarRegions()
    {
        if (TitleBar.XamlRoot is null)
            return;

        var scale = TitleBar.XamlRoot.RasterizationScale;
        CaptionButtonsColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / scale);

        var bounds = SearchBox.TransformToVisual(null).TransformBounds(new Rect(0, 0, SearchBox.ActualWidth, SearchBox.ActualHeight));
        var rect = new RectInt32(
            (int)Math.Round(bounds.X * scale), (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale), (int)Math.Round(bounds.Height * scale));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
    }

    // ---- Title bar search: suggestions for people / places / albums, Enter = smart search ----

    private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;
        var text = sender.Text;
        var suggestions = await AppServices.Library.SuggestAsync(text);
        if (sender.Text == text)
            sender.ItemsSource = suggestions;
    }

    private void SearchBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        // Handled in QuerySubmitted (args.ChosenSuggestion), so arrow keys only preview.
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        sender.ItemsSource = null;
        switch (args.ChosenSuggestion)
        {
            case Suggestion { Kind: SuggestionKind.Person } person:
                Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter { PersonIds = [person.Id] }));
                break;
            case Suggestion { Kind: SuggestionKind.Place } place:
                Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter { City = place.Id }));
                break;
            case Suggestion { Kind: SuggestionKind.Album } album:
                var dto = (await AppServices.Library.GetAlbumsAsync()).FirstOrDefault(a => a.Id == album.Id);
                if (dto is not null)
                    Navigate(typeof(TimelinePage), TimelineArgs.ForAlbum(dto));
                break;
            default:
                if (!string.IsNullOrWhiteSpace(args.QueryText))
                    Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter { Text = args.QueryText.Trim() }));
                break;
        }
        sender.Text = "";
    }

    // ---- Saved searches under "Поиск" ----

    /// <summary>Rebuilds the saved-search entries and selects <paramref name="selectTag"/> if given.</summary>
    public void RefreshSavedSearches(string? selectTag = null)
    {
        SearchItem.MenuItems.Clear();
        foreach (var saved in AppServices.Settings.Current.SavedSearches.OrderBy(s => s.Name))
        {
            SearchItem.MenuItems.Add(new NavigationViewItem
            {
                Content = saved.Name,
                Tag = "saved:" + saved.Name,
                DataContext = saved,
                Icon = new FontIcon { Glyph = "" },
            });
        }
        SearchItem.IsExpanded = false;
        SearchItem.IsExpanded = true;

        if (selectTag is not null && FindItem(Nav.MenuItems, selectTag) is { } item)
        {
            _syncingSelection = true;
            Nav.SelectedItem = item;
            _syncingSelection = false;
        }
    }

    private void UpdateStatus()
    {
        var c = AppServices.Connection;
        var library = AppServices.Library;
        (StatusText.Text, StatusDot.Fill) = c.Route switch
        {
            ConnectionRoute.Local => (T("Локальная сеть"), new SolidColorBrush(ColorHelper.FromArgb(255, 0x3F, 0xB9, 0x50))),
            ConnectionRoute.External => (T("Через интернет"), new SolidColorBrush(ColorHelper.FromArgb(255, 0x3B, 0x82, 0xF6))),
            _ when library.HasData => (T("Офлайн · из кэша"), new SolidColorBrush(Colors.Orange)),
            _ => (T("Нет подключения"), new SolidColorBrush(Colors.Gray)),
        };

        // Background work is shown next to the connection state.
        StatusBusy.IsActive = library.Activity != LibraryActivity.Idle;
        StatusActivity.Text = library.Activity switch
        {
            LibraryActivity.Syncing => library.HasData
                ? T("Синхронизация…")
                : F("Первая синхронизация: {0:N0}", library.SyncedRecords),
            LibraryActivity.Prefetching => F("Миниатюры {0:N0} из {1:N0}", library.PrefetchDone, library.PrefetchTotal),
            _ when library.LastError is not null => Core.Lang.Pick("⚠ Синхронизация не удалась", "⚠ Sync failed"),
            _ when UploadStatusText() is { Length: > 0 } upload => upload,
            _ => "",
        };
        StatusActivity.Visibility = Ui.Visible(StatusActivity.Text.Length > 0);
        ToolTipService.SetToolTip(StatusActivity, library.LastError);

        UserCard.Visibility = c.User is null ? Visibility.Collapsed : Visibility.Visible;
        UserName.Text = c.User?.Name ?? "";
        UserPicture.DisplayName = c.User?.Name ?? "";
        ServerText.Text = c.User is null ? "" : $"{c.User.Email} · Immich {c.ServerVersion}";
    }

    private string UploadStatusText()
    {
        var upload = AppServices.Upload;
        if (!upload.IsRunning)
            return upload.Progress.Snapshot().AwaitingConfirmation is > 0 and var n ? F("Загрузка: ждёт подтверждения ({0:N0})", n) : "";
        StatusBusy.IsActive = !upload.Pause.IsPaused;
        var p = upload.Progress.Snapshot();
        if (upload.Pause.IsPaused)
            return T("Загрузка на паузе");
        return p.ToUpload > 0 ? F("Загрузка {0:N0} из {1:N0}", p.Uploaded, p.ToUpload) : T("Проверка файлов для загрузки…");
    }

    // ---- Drag & drop anywhere in the window opens the upload page ----

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = T("Загрузить в Immich");
        }
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        var deferral = e.GetDeferral();
        var items = await e.DataView.GetStorageItemsAsync();
        deferral.Complete();
        var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (paths.Count > 0)
            Navigate(typeof(UploadPage), new UploadArgs(paths));
    }

    // ---- Albums under "Альбомы" ----

    private string? _sidebarAlbumsKey;
    private Grid? _albumDropTarget;
    private bool _creatingAlbum;

    private void NewAlbumMenu_Click(object sender, RoutedEventArgs e) => CreateAlbumFromMenu();

    internal void CreateAlbumFromMenu() =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () => await CreateEmptyAlbumAsync());

    internal async Task CreateEmptyAlbumAsync()
    {
        if (_creatingAlbum)
            return;
        if (AppServices.Connection.Client is not { } client)
        {
            ShowNotice(T("Для создания альбома нужно подключение к Immich."), InfoBarSeverity.Warning);
            return;
        }

        _creatingAlbum = true;
        try
        {
            var name = new TextBox { PlaceholderText = T("Название альбома") };
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                Title = T("Новый альбом"),
                Content = name,
                PrimaryButtonText = T("Создать"),
                CloseButtonText = T("Отмена"),
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
            };
            name.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(name.Text);
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;

            var created = await client.CreateAlbumAsync(name.Text.Trim(), []);
            Navigate(typeof(AlbumsPage), created);
            await LoadSidebarAlbumsAsync(created);
            _ = AppServices.Library.SyncNowAsync();
        }
        catch (Exception ex)
        {
            ShowNotice(T("Не удалось создать альбом. ") + ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            _creatingAlbum = false;
        }
    }

    internal void BeginAlbumDrag(ImageSource? photo, int count)
    {
        if (AlbumsItem.MenuItems.Count > 0)
        {
            Nav.IsPaneOpen = true;
            AlbumsItem.IsExpanded = true;
        }

        AlbumDragImage.Source = photo;
        AlbumDragCountText.Text = count.ToString("N0");
        AlbumDragCountBadge.Visibility = Ui.Visible(count > 1);
        AlbumDragPreview.Visibility = Visibility.Visible;
    }

    private NavigationViewItem? AlbumDropItemAt(Point position) =>
        Nav.IsPaneOpen && AlbumsItem.IsExpanded
            ? VisualTreeHelper.FindElementsInHostCoordinates(position, Nav)
                .OfType<NavigationViewItem>()
                .FirstOrDefault(item => item.DataContext is AlbumDto)
            : null;

    internal void UpdateAlbumDrag(Point position)
    {
        const double offset = 16;
        var width = AlbumDragPreview.Width;
        var height = AlbumDragPreview.Height;
        var x = position.X + offset + width <= Root.ActualWidth ? position.X + offset : position.X - offset - width;
        var y = position.Y + offset + height <= Root.ActualHeight ? position.Y + offset : position.Y - offset - height;
        AlbumDragPosition.X = Math.Clamp(x, 0, Math.Max(0, Root.ActualWidth - width));
        AlbumDragPosition.Y = Math.Clamp(y, 0, Math.Max(0, Root.ActualHeight - height));

        var target = AlbumDropItemAt(position)?.Content as Grid;
        if (target == _albumDropTarget)
            return;
        ClearAlbumDropTarget();
        _albumDropTarget = target;
        AlbumDragPreviewAccent.Visibility = Ui.Visible(target is not null);
        if (target is not null)
            target.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
    }

    internal void EndAlbumDrag()
    {
        AlbumDragPreview.Visibility = Visibility.Collapsed;
        AlbumDragPreviewAccent.Visibility = Visibility.Collapsed;
        AlbumDragImage.Source = null;
        ClearAlbumDropTarget();
    }

    private void ClearAlbumDropTarget()
    {
        if (_albumDropTarget is not null)
            _albumDropTarget.ClearValue(Grid.BorderBrushProperty);
        _albumDropTarget = null;
    }

    internal async Task DropInAlbumAsync(Point position, string[] ids)
    {
        if (AlbumDropItemAt(position)?.DataContext is not AlbumDto album)
            return;

        try
        {
            var queued = await AppServices.Library.ApplyAsync(new LibraryOp(LibraryOp.AlbumAdd, ids, Value: album.Id));
            var suffix = queued && !Core.Demo.DemoMode.IsOn ? T(" Отправится в Immich при подключении.") : "";
            ShowNotice(F("В «{0}» добавлено {1}.{2}", album.AlbumName, Core.Ru.Photos(ids.Length), suffix), InfoBarSeverity.Success, album.Id);
        }
        catch (Exception ex)
        {
            ShowNotice(F("Не удалось добавить фото в «{0}». {1}", album.AlbumName, ex.Message), InfoBarSeverity.Error);
        }
    }

    private async Task LoadSidebarAlbumsAsync(AlbumDto? created = null)
    {
        List<AlbumDto> albums;
        try
        {
            albums = (await AppServices.Library.GetAlbumsAsync())
                .OrderByDescending(a => a.LastModifiedAssetTimestamp ?? a.UpdatedAt ?? DateTime.MinValue)
                .ToList();
        }
        catch (Exception)
        {
            return;
        }

        if (created is not null)
        {
            albums.RemoveAll(album => album.Id == created.Id);
            albums.Insert(0, created);
        }

        // Rebuild only when the list really changed, so the menu does not flicker after every sync.
        var key = string.Join("|", albums.Select(a => a.Id + a.AlbumName + a.AlbumThumbnailAssetId));
        if (key == _sidebarAlbumsKey)
            return;
        _sidebarAlbumsKey = key;
        AlbumsItem.MenuItems.Clear();

        foreach (var album in albums)
        {
            // The standard Icon slot is a ~16 px glyph box; covers get their own square thumbnail in the content instead.
            var cover = new Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
            var coverFrame = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(6),
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                Child = new Grid
                {
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = 14, Foreground = (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"] },
                        cover,
                    },
                },
            };
            var label = new TextBlock { Text = album.AlbumName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var content = new Grid { ColumnSpacing = 12, Margin = new Thickness(-8, 2, 0, 2),
                BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(6) };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(label, 1);
            content.Children.Add(coverFrame);
            content.Children.Add(label);

            var item = new NavigationViewItem
            {
                Content = content,
                Tag = "album:" + album.Id,
                DataContext = album,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            cover.Loaded += async (_, _) =>
            {
                if (cover.Source is null)
                    await LoadAlbumCoverAsync(cover, album);
            };
            ToolTipService.SetToolTip(item, album.AlbumName);
            AlbumsItem.MenuItems.Add(item);
        }

        // Children added after the first layout are not realized until the item is re-expanded.
        // The list starts closed; it is refreshed in place only while open.
        if (AlbumsItem.IsExpanded)
        {
            AlbumsItem.IsExpanded = false;
            AlbumsItem.IsExpanded = true;
        }
    }

    private static async Task LoadAlbumCoverAsync(Image cover, AlbumDto album)
    {
        if (album.AlbumThumbnailAssetId is not { } id)
            return;
        cover.Source = await ImageLoader.FromBytesAsync(await AppServices.Media.GetAsync(id, MediaKind.Thumbnail), 96);
    }

    // ---- Navigation ----

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingSelection)
            return;

        if (args.IsSettingsSelected)
        {
            Navigate(typeof(SettingsPage));
            return;
        }

        if (args.SelectedItem is not NavigationViewItem { Tag: string tag } item)
            return;

        switch (tag)
        {
            case "home": Navigate(typeof(HomePage)); break;
            case "photos": Navigate(typeof(TimelinePage), TimelineArgs.AllPhotos); break;
            case "favorites": Navigate(typeof(TimelinePage), TimelineArgs.Favorites); break;
            case "archive": Navigate(typeof(TimelinePage), TimelineArgs.Archive); break;
            case "trash": Navigate(typeof(TimelinePage), TimelineArgs.Trash); break;
            case "albums": Navigate(typeof(AlbumsPage)); break;
            case "search": Navigate(typeof(SearchPage), new SearchArgs(new SearchFilter())); break;
            case "map": Navigate(typeof(MapPage)); break;
            case "people": Navigate(typeof(PeoplePage)); break;
            case "upload": Navigate(typeof(UploadPage)); break;
            case "sharing": Navigate(typeof(PlaceholderPage), Placeholders.Sharing); break;
            case "locked": Navigate(typeof(PlaceholderPage), Placeholders.Locked); break;
            default:
                if (tag.StartsWith("album:", StringComparison.Ordinal) && item.DataContext is AlbumDto album)
                    Navigate(typeof(TimelinePage), TimelineArgs.ForAlbum(album));
                else if (tag.StartsWith("saved:", StringComparison.Ordinal) && item.DataContext is SavedSearch saved)
                    Navigate(typeof(SearchPage), new SearchArgs(saved.Filter, saved.Name));
                break;
        }
    }

    // WinUI's scroll bar template can keep the OS language even with an app language override.
    private static void LabelScrollBars(DependencyObject node)
    {
        if (node is Microsoft.UI.Xaml.Controls.Primitives.ScrollBar bar)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar,
                bar.Orientation == Orientation.Vertical
                    ? Pick("Прокрутка по вертикали", "Vertical scroll bar")
                    : Pick("Прокрутка по горизонтали", "Horizontal scroll bar"));
            return;
        }
        for (int i = 0, count = VisualTreeHelper.GetChildrenCount(node); i < count; ++i)
            LabelScrollBars(VisualTreeHelper.GetChild(node, i));
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs e)
    {
        if (e.Content is FrameworkElement page)
            page.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LabelScrollBars(page));

        // The viewer keeps whatever was selected underneath it.
        if (e.SourcePageType == typeof(ViewerPage))
            return;

        var tag = e.Parameter is INavTarget target ? target.NavTag
            : e.SourcePageType == typeof(HomePage) ? "home"
            : e.SourcePageType == typeof(AlbumsPage) ? "albums"
            : e.SourcePageType == typeof(MapPage) ? "map"
            : e.SourcePageType == typeof(UploadPage) ? "upload"
            : e.SourcePageType == typeof(TimelinePage) ? "photos"
            : null;

        _syncingSelection = true;
        if (e.SourcePageType == typeof(SettingsPage))
            Nav.SelectedItem = Nav.SettingsItem;
        else if (tag is not null && FindItem(Nav.MenuItems, tag) is { } item)
            Nav.SelectedItem = item;
        _syncingSelection = false;
    }

    private static NavigationViewItem? FindItem(IList<object> items, string tag)
    {
        foreach (var item in items.OfType<NavigationViewItem>())
        {
            if (item.Tag as string == tag)
                return item;
            if (FindItem(item.MenuItems, tag) is { } child)
                return child;
        }
        return null;
    }
}
