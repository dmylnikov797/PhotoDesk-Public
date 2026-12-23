using System.Globalization;
using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A photo on the viewer's thumbnail strip; the one on screen is shown brighter.</summary>
public sealed class StripItem(LibraryAsset asset, string? yearLabel, bool startsNextYear, bool showYearMarkers) : Item
{
    private bool _current;

    public GridPhoto Photo { get; } = new(asset);
    public string? YearLabel { get; } = yearLabel;
    public bool StartsNextYear { get; } = startsNextYear;
    public Brush Outline => showYearMarkers && _current ? Brush.White : Brush.Transparent;

    public double Dim => _current ? 1 : 0.5;
    public double ThumbnailScale => _current ? 1.15 : 1;

    public bool IsCurrent
    {
        get => _current;
        set
        {
            if (_current == value)
                return;
            _current = value;
            Changed(nameof(Dim));
            Changed(nameof(ThumbnailScale));
            Changed(nameof(Outline));
        }
    }
}

/// <summary>
/// Photos full screen, one at a time (<see cref="PhotoPager"/>): swipe sideways for the next, down to close, up for the
/// details; two fingers or a double tap to zoom; a tap shows or hides the bars. A strip of thumbnails over the buttons
/// jumps anywhere. Videos play in the app. At the bottom: share, favorite, details and the trash — a photo put in the
/// trash can be brought back with "Отменить" for a few seconds. Opened from the trash, the last button restores instead.
/// </summary>
public sealed class ViewerPage : ContentPage
{
    private static CultureInfo Ru => Core.Lang.Culture;

    private List<LibraryAsset> _photos;
    private readonly PhotoPager _pager;
    private readonly Label _date = new() { TextColor = Colors.White, FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold };
    private readonly Label _counter = new() { TextColor = Color.FromArgb("#BBFFFFFF"), FontSize = TextSize.Caption };
    private readonly ImageButton _favorite = Ui.Icon("ic_heart_o_w.png", 52);
    private readonly Grid _top;
    private readonly Grid _bottom;
    private readonly Border? _peopleBadge;
    private readonly VerticalStackLayout? _peopleRows;
    private int _peopleRequest;
    private readonly CollectionView _strip = new()
    {
        HeightRequest = 60,
        SelectionMode = SelectionMode.Single,
        ItemsLayout = new LinearItemsLayout(ItemsLayoutOrientation.Horizontal) { ItemSpacing = 4 },
        HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
    };
    private List<StripItem> _stripItems = [];
    private StripItem? _currentItem;
    private readonly bool _inTrash;
    private readonly bool _showYearMarkers;
    private (LibraryAsset Asset, int Index)? _trashed;
    private bool _barsShown = true;

    public ViewerPage(IReadOnlyList<LibraryAsset> photos, int index, bool inTrash = false, bool showYearMarkers = false)
    {
        _inTrash = inTrash;
        _showYearMarkers = showYearMarkers;
        _pager = new PhotoPager { FillPhotos = showYearMarkers };
        if (showYearMarkers)
            _strip.HeightRequest += 20;
        BackgroundColor = Colors.Black;
        Shell.SetTabBarIsVisible(this, false);
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);
        _photos = photos.ToList();

        _pager.PositionChanged += _ => ShowCurrent();
        _pager.Tapped += ToggleBars;
        _pager.PhotoOpened += () => SetPhotoMode(true);
        _pager.PlayTapped += async i => await PlayAsync(i);
        _pager.Swiped += async direction =>
        {
            if (direction < 0)
                await GoBackAsync();
            else
                await ShowDetailsAsync();
        };

        var back = Ui.Icon("ic_back_w.png", 48);
        back.Clicked += async (_, _) => await GoBackAsync();
        _top = new Grid
        {
            Padding = new Thickness(4, 32, 12, 10),
            Background = new LinearGradientBrush(
                [new GradientStop(Color.FromArgb("#99000000"), 0), new GradientStop(Colors.Transparent, 1)], new Point(0, 0), new Point(0, 1)),
            VerticalOptions = LayoutOptions.Start,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        };
        _top.Add(back);
        _top.Add(new VerticalStackLayout { VerticalOptions = LayoutOptions.Center, Children = { _date, _counter } }, 1);

        var share = Ui.Icon("ic_share_w.png", 52);
        share.Clicked += async (_, _) => await ShareAsync();
        _favorite.Clicked += async (_, _) => await ToggleFavoriteAsync();
        var info = Ui.Icon("ic_info_w.png", 52);
        info.Clicked += async (_, _) => await ShowDetailsAsync();
        var trash = Ui.Icon(inTrash ? "ic_restore_w.png" : "ic_trash_w.png", 52);
        trash.Clicked += async (_, _) =>
        {
            if (_inTrash)
                await RestoreAsync();
            else
                await TrashAsync();
        };

        _strip.ItemTemplate = new DataTemplate(() =>
        {
            var image = new Image { Aspect = Aspect.AspectFill, WidthRequest = 40, HeightRequest = 52 };
            image.SetBinding(Image.SourceProperty, "Photo.Image");
            var frame = new ViewerThumbnail
            {
                Content = image, WidthRequest = 40, HeightRequest = 52, StrokeThickness = showYearMarkers ? 1 : 0,
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
                StrokeShape = new RoundRectangle { CornerRadius = 6 }, BackgroundColor = Color.FromArgb("#33FFFFFF"),
            };
            frame.SetBinding(OpacityProperty, nameof(StripItem.Dim));
            frame.SetBinding(Border.StrokeProperty, nameof(StripItem.Outline));
            frame.SetBinding(ViewerThumbnail.TargetScaleProperty, nameof(StripItem.ThumbnailScale));
            var slot = new Grid { WidthRequest = 46, HeightRequest = 60, Children = { frame } };
            if (!showYearMarkers)
                return slot;

            var year = new Label { TextColor = Colors.White, FontSize = TextSize.Caption, HeightRequest = 20 };
            year.SetBinding(Label.TextProperty, nameof(StripItem.YearLabel));
            var column = new VerticalStackLayout { Children = { year, slot } };
            var divider = new BoxView { Color = Color.FromArgb("#60FFFFFF"), WidthRequest = 1, Margin = new Thickness(5, 6, 6, 4) };
            divider.SetBinding(IsVisibleProperty, nameof(StripItem.StartsNextYear));
            return new HorizontalStackLayout { Children = { divider, column } };
        });
        _strip.SelectionChanged += (_, e) =>
        {
            if (e.CurrentSelection.FirstOrDefault() is not StripItem item)
                return;
            _strip.SelectedItem = null;
            var i = _stripItems.IndexOf(item);
            if (i >= 0 && i != _pager.Position)
                _pager.ScrollTo(i);
        };

        var actions = new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star),
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star),
            },
        };
        actions.Add(share);
        actions.Add(_favorite, 1);
        actions.Add(info, 2);
        actions.Add(trash, 3);
        _bottom = new Grid
        {
            Padding = new Thickness(12, 10, 12, 28),
            RowSpacing = 8,
            Background = new LinearGradientBrush(
                [new GradientStop(Colors.Transparent, 0), new GradientStop(Color.FromArgb("#99000000"), 0.35f)], new Point(0, 0), new Point(0, 1)),
            VerticalOptions = LayoutOptions.End,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
        };
        if (showYearMarkers)
        {
            _peopleRows = new VerticalStackLayout { Spacing = 6 };
            _peopleBadge = new Border
            {
                Content = _peopleRows, Padding = new Thickness(12, 8), MaximumWidthRequest = 220,
                BackgroundColor = Color.FromArgb("#E00E1013"), StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 12 },
                HorizontalOptions = LayoutOptions.End, IsVisible = false,
            };
            _bottom.Add(_peopleBadge);
        }
        _bottom.Add(_strip, 0, 1);
        _bottom.Add(actions, 0, 2);

        Content = new Grid { Children = { _pager, _top, _bottom } };
        ShowPhotos(index);
    }

    private ViewerBack? _back;
    private bool _closing;
    private bool InPhotoMode => _showYearMarkers && !_pager.FillPhotos;

    private sealed class ViewerBack(ViewerPage page) : AndroidX.Activity.OnBackPressedCallback(true)
    {
        public override void HandleOnBackPressed() => _ = page.GoBackAsync();
    }

    private void SetPhotoMode(bool open)
    {
        if (!_showYearMarkers || open == InPhotoMode)
            return;
        _pager.FillPhotos = !open;
        _strip.IsVisible = !open && _photos.Count > 1;
        _pager.Show(_photos, _pager.Position);
        ShowCurrent();
        if (!open)
            ScrollStrip(false);
    }

    private async Task GoBackAsync()
    {
        if (InPhotoMode)
        {
            SetPhotoMode(false);
            return;
        }
        if (_closing)
            return;
        _closing = true;
        try { await Navigation.PopAsync(); }
        finally { _closing = false; }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        MainActivity.SetBlackBars(true);
        if (_back is null && Platform.CurrentActivity is MainActivity activity)
        {
            _back = new ViewerBack(this);
            activity.OnBackPressedDispatcher.AddCallback(_back);
        }
    }

    protected override void OnDisappearing()
    {
        _back?.Remove();
        _back = null;
        base.OnDisappearing();
        MainActivity.SetBlackBars(false);
    }

    private LibraryAsset? Current => _pager.Position >= 0 && _pager.Position < _photos.Count ? _photos[_pager.Position] : null;

    private void ShowCurrent()
    {
        if (Current is not { } asset)
            return;
        var stored = asset.LocalDateTime;
        var hasDate = DateTime.TryParse(stored[..Math.Min(19, stored.Length)], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
        _date.Text = hasDate
            ? d.ToString("d MMMM yyyy, HH:mm", Ru)
            : T("Без даты");
        _counter.Text = F("{0:N0} из {1:N0}", _pager.Position + 1, _photos.Count);
        _favorite.Source = asset.IsFavorite ? "ic_heart_w.png" : "ic_heart_o_w.png";
        if (_peopleBadge is not null)
            _ = ShowPeopleAsync(asset, hasDate ? DateOnly.FromDateTime(d) : null);
        if (_pager.Position < _stripItems.Count && _stripItems[_pager.Position] is var item && item != _currentItem)
        {
            var animate = _currentItem is not null;
            if (_currentItem is not null)
                _currentItem.IsCurrent = false;
            item.IsCurrent = true;
            _currentItem = item;
            ScrollStrip(animate);
        }
    }

    private async Task ShowPeopleAsync(LibraryAsset asset, DateOnly? taken)
    {
        if (_peopleBadge is not { } badge || _peopleRows is not { } rows)
            return;
        badge.IsVisible = false;
        rows.Clear();
        var request = ++_peopleRequest;
        if (InPhotoMode || Phone.Db is not { } db || asset.IsVideo)
            return;

        var people = await Task.Run(() => db.GetAssetPeople(asset.Id));
        if (request != _peopleRequest || Current?.Id != asset.Id || Phone.Db != db)
            return;

        var named = people.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList();
        foreach (var person in named.Take(2))
        {
            rows.Add(new Label
            {
                Text = person.Name, TextColor = Colors.White, FontAttributes = FontAttributes.Bold,
                MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation,
            });
            if (AgeAtCapture(person, taken) is { } age)
                rows.Add(new Label { Text = age, TextColor = Colors.Gainsboro, FontSize = TextSize.Caption });
        }
        if (named.Count > 2)
        {
            var more = new Button
            {
                Text = F("Ещё {0}", named.Count - 2), TextColor = Colors.White,
                BackgroundColor = Colors.Transparent, Padding = 0, MinimumHeightRequest = 44,
                HorizontalOptions = LayoutOptions.Start,
            };
            more.Clicked += async (_, _) => await DisplayAlertAsync(T("Люди на фото"), string.Join("\n", named.Select(p =>
                AgeAtCapture(p, taken) is { } age ? $"{p.Name} · {age}" : p.Name)), T("Закрыть"));
            rows.Add(more);
        }
        badge.IsVisible = named.Count > 0;
    }

    private static string? AgeAtCapture(PersonDto person, DateOnly? taken)
    {
        if (person.BirthDate is not { } born || taken is not { } date || date < born)
            return null;
        var age = date.Year - born.Year;
        if (date < born.AddYears(age))
            age--;
        return F("{0} на фото", Core.Ru.Years(age));
    }

    /// <summary>The photos (again, after one left or came back) on the pager and the strip, at <paramref name="index"/>.</summary>
    private void ShowPhotos(int index)
    {
        _stripItems = new List<StripItem>(_photos.Count);
        string? previousYear = null;
        foreach (var photo in _photos)
        {
            var year = _showYearMarkers && photo.LocalDateTime.Length >= 4 ? photo.LocalDateTime[..4] : null;
            var startsYear = year != previousYear;
            _stripItems.Add(new StripItem(photo, startsYear ? year : null, startsYear && _stripItems.Count > 0, _showYearMarkers));
            previousYear = year;
        }
        _currentItem = null;
        _strip.ItemsSource = _stripItems;
        _strip.IsVisible = !InPhotoMode && _photos.Count > 1;
        _pager.Show(_photos, index);
        ShowCurrent();
        // The strip has just been given its items and has no size yet: once it is laid out, to the photo on screen.
        var initialItem = _currentItem;
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(300), () =>
        {
            if (_currentItem == initialItem)
                ScrollStrip(animate: false);
        });
    }

    private void ScrollStrip(bool animate)
    {
        if (_pager.Position >= 0 && _pager.Position < _stripItems.Count)
            _strip.ScrollTo(_pager.Position, position: ScrollToPosition.Center, animate: animate);
    }

    private sealed class ViewerThumbnail : Border
    {
        public static readonly BindableProperty TargetScaleProperty = BindableProperty.Create(
            "TargetScale", typeof(double), typeof(ViewerThumbnail), 1d,
            propertyChanged: (view, _, value) =>
            {
                var thumbnail = (ViewerThumbnail)view;
                _ = thumbnail.ScaleToAsync((double)value, 180, Easing.CubicOut);
            });
    }

    private void ToggleBars()
    {
        _barsShown = !_barsShown;
        _ = _top.FadeToAsync(_barsShown ? 1 : 0, 150);
        _ = _bottom.FadeToAsync(_barsShown ? 1 : 0, 150);
        _top.InputTransparent = _bottom.InputTransparent = !_barsShown;
    }

    // ---- Video ----

    private async Task PlayAsync(int index)
    {
        if (index < 0 || index >= _photos.Count)
            return;
        if (Phone.Connection.Client is not { } client || client.Credentials.AccessToken is null)
        {
            Snack.Show(T("Видео смотрится при связи с сервером Immich."), above: _bottom);
            return;
        }
        await Navigation.PushAsync(new VideoPage(client, _photos[index].Id, _date.Text));
    }

    // ---- Share ----

    private async Task ShareAsync()
    {
        if (Current is not { } asset)
            return;
        if (await Phone.Media.GetFileAsync(asset.Id, MediaKind.Preview) is not { } cached)
        {
            Snack.Show(T("Фото ещё не загрузилось с сервера."), above: _bottom);
            return;
        }
        // The cache file has no extension; messengers want a .jpg.
        var path = System.IO.Path.Combine(FileSystem.CacheDirectory, F("Фото {0}.jpg", _date.Text.Replace(':', '-')));
        File.Copy(cached, path, true);
        await Share.Default.RequestAsync(new ShareFileRequest { Title = T("Фото"), File = new ShareFile(path, "image/jpeg") });
    }

    // ---- Favorite ----

    private async Task ToggleFavoriteAsync()
    {
        if (Current is not { } asset)
            return;
        var index = _pager.Position;
        var updated = asset with { IsFavorite = !asset.IsFavorite };
        _photos[index] = updated;
        ShowCurrent();
        try
        {
            await Phone.ApplyAsync(new LibraryOp(LibraryOp.Favorite, [asset.Id], updated.IsFavorite));
        }
        catch (Exception ex)
        {
            _photos[index] = asset;
            ShowCurrent();
            Snack.Problem(ex, ToggleFavoriteAsync, _bottom);
        }
    }

    // ---- Trash ----

    private async Task TrashAsync()
    {
        if (Current is not { } asset)
            return;
        var index = _pager.Position;
        try
        {
            await Phone.ApplyAsync(new LibraryOp(LibraryOp.Trash, [asset.Id]));
        }
        catch (Exception ex)
        {
            Snack.Problem(ex, TrashAsync, _bottom);
            return;
        }
        _photos.RemoveAt(index);
        _trashed = (asset, index);
        if (_photos.Count == 0)
        {
            await Navigation.PopAsync();
            return;
        }
        ShowPhotos(Math.Min(index, _photos.Count - 1));
        ShowUndo(asset.IsVideo ? T("Видео в корзине") : T("Фото в корзине"));
    }

    private void ShowUndo(string text) =>
        Snack.Show(text + (Phone.IsOffline ? T(" (уйдёт на сервер при связи)") : ""), T("Отменить"), UndoTrashAsync, _bottom);

    private async Task UndoTrashAsync()
    {
        if (_trashed is not { } trashed)
            return;
        _trashed = null;
        try
        {
            await Phone.ApplyAsync(new LibraryOp(LibraryOp.Restore, [trashed.Asset.Id]));
        }
        catch (Exception ex)
        {
            Snack.Show(T("Не получилось вернуть фото: ") + Ui.Problem(ex), above: _bottom);
            return;
        }
        var at = Math.Min(trashed.Index, _photos.Count);
        _photos.Insert(at, trashed.Asset);
        ShowPhotos(at);
    }

    /// <summary>Opened from the trash: the photo goes back to the library (and leaves this list), with "Отменить".</summary>
    private async Task RestoreAsync()
    {
        if (Current is not { } asset)
            return;
        var index = _pager.Position;
        try
        {
            await Phone.ApplyAsync(new LibraryOp(LibraryOp.Restore, [asset.Id]));
        }
        catch (Exception ex)
        {
            Snack.Problem(ex, RestoreAsync, _bottom);
            return;
        }
        _photos.RemoveAt(index);
        if (_photos.Count == 0)
        {
            Snack.Show(T("Фото возвращено из корзины"));
            await Navigation.PopAsync();
            return;
        }
        ShowPhotos(Math.Min(index, _photos.Count - 1));
        Snack.Show(T("Фото возвращено из корзины"), T("Отменить"), async () =>
        {
            await Phone.ApplyAsync(new LibraryOp(LibraryOp.Trash, [asset.Id]));
            _photos.Insert(Math.Min(index, _photos.Count), asset);
            ShowPhotos(Math.Min(index, _photos.Count - 1));
        }, _bottom);
    }

    // ---- Details ----

    private async Task ShowDetailsAsync()
    {
        if (Current is not { } asset)
            return;
        var page = new DetailsPage(asset.Id);
        page.Changed += changed =>
        {
            // A new date: the photo keeps its place here; the grids pick up the new order from the library.
            var i = _photos.FindIndex(p => p.Id == changed.Id);
            if (i >= 0)
                _photos[i] = changed;
            ShowCurrent();
        };
        await Navigation.PushAsync(page);
    }
}

/// <summary>A video full screen, with Android's play/pause and position bar.</summary>
public sealed class VideoPage : ContentPage
{
    public VideoPage(PhotoDesk.Core.Immich.ImmichClient client, string id, string title)
    {
        BackgroundColor = Colors.Black;
        Shell.SetTabBarIsVisible(this, false);
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);
        var proxy = new PhotoDesk.Core.Immich.VideoProxy(() => Phone.Connection.Client == client ? client : null);
        var player = new VideoPlayer { Url = proxy.UrlFor(id).AbsoluteUri };
        var wheel = new ActivityIndicator { IsRunning = true, Color = Colors.White, WidthRequest = 48, HeightRequest = 48, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
        var message = new Label { TextColor = Colors.White, FontSize = TextSize.Body, Margin = new Thickness(24), HorizontalTextAlignment = TextAlignment.Center, VerticalOptions = LayoutOptions.Center, IsVisible = false };
        player.Started += () => wheel.IsVisible = false;
        player.Failed += () =>
        {
            wheel.IsVisible = false;
            message.Text = T("Не получилось воспроизвести видео: нет связи с сервером или телефон не умеет этот формат.");
            message.IsVisible = true;
        };
        var back = Ui.Icon("ic_back_w.png", 48);
        back.Clicked += async (_, _) => await Navigation.PopAsync();
        var bar = new Grid
        {
            Padding = new Thickness(4, 32, 12, 8),
            VerticalOptions = LayoutOptions.Start,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        };
        bar.Add(back);
        bar.Add(new Label { Text = title, TextColor = Colors.White, FontSize = TextSize.Body, VerticalOptions = LayoutOptions.Center }, 1);
        Content = new Grid { Children = { player, wheel, message, bar } };
        Disappearing += (_, _) => { player.Stop(); proxy.Dispose(); };
    }
}
