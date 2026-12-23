using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>What a set of photos is, for the actions offered on selected ones.</summary>
public enum AssetsKind
{
    /// <summary>Ordinary photos: share, favorite, album, trash; archive and a link under "ещё".</summary>
    Library,
    /// <summary>An album: as ordinary photos, with "убрать из альбома" instead of "в альбом".</summary>
    Album,
    /// <summary>The archive: share, back to the timeline, trash.</summary>
    Archive,
    /// <summary>The trash: restore.</summary>
    Trash,
}

/// <summary>
/// A grid of photos, month by month: the timeline, favorites, the archive, the trash, an album, a person, a place,
/// search results. A tap opens the photo; a long press (or the circle by a day) starts selecting, and a bar offers what
/// fits the set (<see cref="AssetsKind"/>). Each change is said at the bottom with "Отменить". When there is nothing to
/// show, the screen says why (<see cref="EmptyState"/>).
/// </summary>
public class AssetsPage : ContentPage
{
    private readonly PhotoGrid _grid = new();
    private readonly Func<LibraryDb, Task<List<LibraryAsset>>> _query;
    private readonly Func<List<LibraryAsset>, string>? _describe;
    private readonly AssetsKind _kind;
    private readonly string? _albumId;
    private readonly (string Icon, string Title, string Text) _whenEmpty;
    private readonly Grid _selectionBar;
    private readonly Label _selectionCount = new()
    {
        TextColor = Colors.White, FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center,
    };
    private bool _stale;

    protected List<LibraryAsset> Assets { get; private set; } = [];

    /// <summary>The grid itself (the timeline puts its memories strip in the grid's first row).</summary>
    protected PhotoGrid Tiles => _grid;
    protected Label Summary { get; } = Ui.Text("", TextSize.Small, muted: true);
    protected EmptyState Empty { get; } = new();

    public AssetsPage(string title, Func<LibraryDb, Task<List<LibraryAsset>>> query, string emptyIcon, string emptyTitle, string emptyText,
        AssetsKind kind = AssetsKind.Library, Func<List<LibraryAsset>, string>? describe = null, string? albumId = null)
    {
        Title = title;
        _query = query;
        _kind = kind;
        _albumId = albumId;
        _describe = describe;
        _whenEmpty = (emptyIcon, emptyTitle, emptyText);
        _grid.Tapped += async index => await Navigation.PushAsync(new ViewerPage(Assets, index, inTrash: _kind == AssetsKind.Trash));

        var layout = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star) } };
        layout.Add(new VerticalStackLayout { Padding = new Thickness(Space.L, Space.S, Space.L, Space.XS), Children = { Summary } });
        layout.Add(Wrap(_grid), 0, 1);
        layout.Add(Empty, 0, 1);

        var close = Ui.Icon("ic_close_w.png");
        close.Clicked += (_, _) => _grid.ClearSelection();
        _selectionBar = new Grid
        {
            IsVisible = false,
            Padding = new Thickness(Space.XS),
            VerticalOptions = LayoutOptions.End,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        }.Paint(VisualElement.BackgroundColorProperty, Theme.Brand);
        _selectionBar.Add(close);
        _selectionBar.Add(_selectionCount, 1);
        var column = 2;
        foreach (var (icon, action) in Actions())
        {
            var button = Ui.Icon(icon, 44);
            button.Clicked += async (_, _) => await action();
            _selectionBar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            _selectionBar.Add(button, column++);
        }
        layout.Add(_selectionBar, 0, 1);
        _grid.SelectionChanged += () =>
        {
            _selectionBar.IsVisible = _grid.IsSelecting;
            _selectionCount.Text = _grid.Selected.Count.ToString(Culture);
        };
        Content = layout;
        // Changed on the phone (in the viewer, say): re-read when shown again.
        this.WhileLoaded(h => Phone.Edited += h, h => Phone.Edited -= h, () => _stale = true);
    }

    // ---- What kinds of sets there are ----

    public static AssetsPage Favorites() => new(T("Избранное"), db => Task.Run(() => db.QueryTimeline(TimelineQuery.Favorites)),
        "heart", T("В избранном пусто"), T("Отметьте фото сердечком — оно появится здесь."));

    public static AssetsPage Archive() => new(T("Архив"), db => Task.Run(() => db.QueryTimeline(TimelineQuery.Archive)),
        "archive", T("Архив пуст"), T("Фото из архива не показываются в ленте, но остаются в библиотеке."), AssetsKind.Archive);

    public static AssetsPage Trash() => new(T("Корзина"), db => Task.Run(() => db.QueryTimeline(TimelineQuery.Trash)),
        "trash", T("Корзина пуста"), T("Удалённые фото лежат здесь, пока корзину не очистят в Immich."), AssetsKind.Trash);

    public static AssetsPage ForAlbum(AlbumDto album) => new(album.AlbumName, db => Task.Run(() => db.QueryTimeline(TimelineQuery.ForAlbum(album.Id))),
        "album", T("В альбоме пусто"), T("Добавьте фото: выделите их в ленте долгим нажатием и выберите «В альбом»."),
        AssetsKind.Album, albumId: album.Id);

    /// <summary>A person's photos; the menu sets their birth date.</summary>
    public static AssetsPage ForPerson(PersonInfo person) => ForPerson(person.Id, person.Name);

    public static AssetsPage ForPerson(string id, string name)
    {
        var page = new AssetsPage(name, db => Task.Run(() => db.Search(new SearchFilter { PersonIds = [id] })),
            "people", T("Фото с этим человеком нет"), "", describe: WithYears);
        page.ToolbarItems.Add(new ToolbarItem
        {
            Text = T("Дата рождения"),
            Order = ToolbarItemOrder.Secondary,
            Command = new Command(async () =>
            {
                var current = Phone.Db?.GetPeople().FirstOrDefault(p => p.Id == id)?.BirthDate;
                await BirthDateEditor.EditAsync(page, id, name, current);
            }),
        });
        return page;
    }

    public static AssetsPage ForPlace(string? country, string city) => new(city,
        db => Task.Run(() => db.Search(new SearchFilter { Country = country, City = city })),
        "place", T("Фото из этого места нет"), "", describe: WithYears);

    /// <summary>Immich's smart search: by meaning ("кот на диване"), on the server.</summary>
    public static AssetsPage ForText(string text) => new(F("«{0}»", text), async db =>
        {
            if (Phone.Connection.Client is not { } client)
                throw new InvalidOperationException(T("Поиск по словам работает при связи с сервером Immich. Без связи можно искать людей, места и альбомы."));
            var found = await client.SmartSearchAsync(new SearchFilter { Text = text }, 250, CancellationToken.None);
            var ids = found.Select(a => a.Id).ToList();
            return await Task.Run(() => db.GetAssets(ids));
        },
        "search", T("Ничего не нашлось"), T("Попробуйте другими словами: «море», «день рождения», «кот на диване»."));

    /// <summary>"120 фото · 1987–2024".</summary>
    private static string WithYears(List<LibraryAsset> assets)
    {
        if (assets.Count == 0)
            return "";
        var first = assets[^1].LocalDateTime;
        var last = assets[0].LocalDateTime;
        return Core.Ru.Photos(assets.Count) + (first.Length >= 4 && last.Length >= 4 && first[..4] != last[..4] ? $" · {first[..4]}–{last[..4]}" : "");
    }

    // ---- Loading ----

    /// <summary>What holds the grid (the timeline puts it in a pull-to-refresh).</summary>
    protected virtual View Wrap(View grid) => grid;

    protected void MarkStale() => _stale = true;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (Assets.Count == 0 || _stale)
            await LoadAsync();
    }

    protected async Task LoadAsync()
    {
        if (Phone.Db is not { HasData: true } db)
        {
            Summary.Text = "";
            Empty.Busy(T("Библиотека загружается"), T("В первый раз это несколько минут. Фото появятся сами — или потяните вниз, чтобы обновить."));
            return;
        }
        _stale = false;
        if (Assets.Count == 0)
            Empty.Busy(T("Открываем библиотеку…"));
        try
        {
            Assets = await _query(db);
        }
        catch (Exception ex)
        {
            Assets = [];
            _grid.Show(Assets);
            Summary.Text = "";
            Empty.Show("cloud_off", T("Не получилось"), Ui.Problem(ex), T("Повторить"), LoadAsync);
            return;
        }
        Summary.Text = _describe?.Invoke(Assets) ?? (Assets.Count == 0 ? "" : Core.Ru.Photos(Assets.Count));
        _grid.Show(Assets);
        if (Assets.Count == 0)
            Empty.Show(_whenEmpty.Icon, _whenEmpty.Title, _whenEmpty.Text);
        else
            Empty.Hide();
    }

    /// <summary>Back while selecting ends the selection instead of leaving.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (!_grid.IsSelecting)
            return base.OnBackButtonPressed();
        _grid.ClearSelection();
        return true;
    }

    // ---- Selected photos ----

    private IEnumerable<(string Icon, Func<Task> Action)> Actions() => _kind switch
    {
        AssetsKind.Trash => [("ic_restore_w.png", RestoreAsync)],
        AssetsKind.Archive => [("ic_share_w.png", ShareAsync), ("ic_unarchive_w.png", UnarchiveAsync), ("ic_trash_w.png", TrashAsync), ("ic_more_w.png", MoreAsync)],
        AssetsKind.Album => [("ic_share_w.png", ShareAsync), ("ic_heart_w.png", FavoriteAsync), ("ic_album_remove_w.png", RemoveFromAlbumAsync), ("ic_trash_w.png", TrashAsync), ("ic_more_w.png", MoreAsync)],
        _ => [("ic_share_w.png", ShareAsync), ("ic_heart_w.png", FavoriteAsync), ("ic_add_w.png", AlbumAsync), ("ic_trash_w.png", TrashAsync), ("ic_more_w.png", MoreAsync)],
    };

    private List<LibraryAsset> SelectedAssets() => _grid.Selected.Where(i => i < Assets.Count).OrderBy(i => i).Select(i => Assets[i]).ToList();

    private string[] SelectedIds() => SelectedAssets().Select(a => a.Id).ToArray();

    /// <summary>The rarer actions, in a menu: the archive, a public link, adding to another album.</summary>
    private async Task MoreAsync()
    {
        var archive = T("В архив");
        var link = T("Публичная ссылка");
        var album = T("Добавить в другой альбом");
        string[] options = _kind switch
        {
            AssetsKind.Archive => [link],
            AssetsKind.Album => [album, archive, link],
            _ => [archive, link],
        };
        var choice = await DisplayActionSheetAsync(F("Выбрано: {0}", _grid.Selected.Count), T("Отмена"), null, options);
        if (choice == archive)
            await ArchiveAsync();
        else if (choice == link)
            await LinkAsync();
        else if (choice == album)
            await AlbumAsync();
    }

    private async Task ShareAsync() => await Sharing.FilesAsync(SelectedAssets());

    private async Task LinkAsync()
    {
        var ids = SelectedIds();
        if (await DisplayAlertAsync(T("Публичная ссылка"),
                F("Кто получит ссылку, увидит {0} без входа в Immich. Ссылку можно удалить в Immich: «Общий доступ» → «Ссылки».", Core.Ru.Photos(ids.Length)),
                T("Создать"), T("Отмена")))
            await Sharing.LinkAsync(ids);
    }

    private async Task FavoriteAsync()
    {
        var selected = SelectedAssets();
        var makeFavorite = !selected.All(a => a.IsFavorite);
        await RunAsync(new LibraryOp(LibraryOp.Favorite, SelectedIds(), makeFavorite),
            makeFavorite ? T("Добавлено в избранное") : T("Убрано из избранного"));
    }

    private async Task AlbumAsync()
    {
        try
        {
            if (await AlbumPicker.AddAsync(this, SelectedIds()) is not { } done)
                return;
            _grid.ClearSelection();
            await LoadAsync();
            Snack.Show(done);
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
        }
    }

    private Task RemoveFromAlbumAsync()
    {
        var ids = SelectedIds();
        return RunAsync(new LibraryOp(LibraryOp.AlbumRemove, ids, Value: _albumId), F("{0} убрано из альбома", Core.Ru.Photos(ids.Length)),
            T("Отменить"), () => RunAsync(new LibraryOp(LibraryOp.AlbumAdd, ids, Value: _albumId), F("{0} снова в альбоме", Core.Ru.Photos(ids.Length))));
    }

    private Task ArchiveAsync()
    {
        var ids = SelectedIds();
        return RunAsync(new LibraryOp(LibraryOp.Visibility, ids, Value: "archive"), F("{0} в архиве", Core.Ru.Photos(ids.Length)),
            T("Отменить"), () => RunAsync(new LibraryOp(LibraryOp.Visibility, ids, Value: "timeline"), F("{0} снова в ленте", Core.Ru.Photos(ids.Length))));
    }

    private Task UnarchiveAsync()
    {
        var ids = SelectedIds();
        return RunAsync(new LibraryOp(LibraryOp.Visibility, ids, Value: "timeline"), F("{0} снова в ленте", Core.Ru.Photos(ids.Length)),
            T("Отменить"), () => RunAsync(new LibraryOp(LibraryOp.Visibility, ids, Value: "archive"), F("{0} в архиве", Core.Ru.Photos(ids.Length))));
    }

    /// <summary>To the trash at once — no "are you sure?": the message that follows has "Отменить".</summary>
    private Task TrashAsync()
    {
        var ids = SelectedIds();
        return RunAsync(new LibraryOp(LibraryOp.Trash, ids), F("{0} в корзине", Core.Ru.Photos(ids.Length)),
            T("Отменить"), () => RunAsync(new LibraryOp(LibraryOp.Restore, ids), F("{0} возвращено из корзины", Core.Ru.Photos(ids.Length))));
    }

    private Task RestoreAsync()
    {
        var ids = SelectedIds();
        return RunAsync(new LibraryOp(LibraryOp.Restore, ids), F("{0} возвращено из корзины", Core.Ru.Photos(ids.Length)),
            T("Отменить"), () => RunAsync(new LibraryOp(LibraryOp.Trash, ids), F("{0} в корзине", Core.Ru.Photos(ids.Length))));
    }

    /// <summary>Does it, rebuilds the grid and says so at the bottom; a failure is said there too, with "Повторить".</summary>
    private async Task RunAsync(LibraryOp op, string done, string? action = null, Func<Task>? onAction = null)
    {
        try
        {
            await Phone.ApplyAsync(op);
        }
        catch (Exception ex)
        {
            Snack.Problem(ex, () => RunAsync(op, done, action, onAction));
            return;
        }
        _grid.ClearSelection();
        await LoadAsync();
        Snack.Show(done + (Phone.IsOffline ? T(" (уйдёт на сервер при связи)") : ""), action, onAction);
    }
}
