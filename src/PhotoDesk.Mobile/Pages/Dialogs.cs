using System.Globalization;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>Setting or clearing a person's birth date (the birthdays and the strip on the timeline use it).</summary>
public static class BirthDateEditor
{
    private static readonly string[] Formats = ["d.M.yyyy", "dd.MM.yyyy", "d/M/yyyy", "d-M-yyyy", "yyyy-MM-dd", "d M yyyy"];

    public static async Task EditAsync(Page page, string personId, string name, DateOnly? current)
    {
        var change = current is null ? T("Указать дату рождения") : T("Изменить дату рождения");
        var clear = T("Убрать дату рождения");
        var choice = current is null
            ? change
            : await page.DisplayActionSheetAsync(F("{0}: {1}", name, current.Value.ToString("d MMMM yyyy", Culture)), T("Отмена"), null, change, clear);
        if (choice == clear)
        {
            await SaveAsync(personId, null, T("Дата рождения убрана."));
            return;
        }
        if (choice != change)
            return;
        var text = await page.DisplayPromptAsync(T("Дата рождения"), F("{0}. Например: 12.06.1987", name), T("Сохранить"), T("Отмена"),
            Pick("дд.мм.гггг", "dd.mm.yyyy"), initialValue: current?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "", keyboard: Keyboard.Default); // i18n: keep
        if (string.IsNullOrWhiteSpace(text))
            return;
        if (!TryParse(text, out var date))
        {
            await page.DisplayAlertAsync(T("Дата рождения"), F("Не понял дату «{0}». Напишите день, месяц и год: 12.06.1987.", text.Trim()), T("Понятно"));
            return;
        }
        await SaveAsync(personId, date, F("Сохранено: {0}", date.ToString("d MMMM yyyy", Culture)));
    }

    /// <summary>"12.06.1987", "12/6/1987", "1987-06-12", "12 июня 1987" — a whole date, not in the future.</summary>
    public static bool TryParse(string text, out DateOnly date)
    {
        text = text.Trim().Replace(',', '.');
        var ok = DateOnly.TryParseExact(text, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
                 || DateOnly.TryParseExact(text, "d MMMM yyyy", Culture, DateTimeStyles.None, out date)
                 || DateOnly.TryParseExact(text, "d MMMM yyyy", CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out date);
        return ok && date.Year >= 1850 && date <= DateOnly.FromDateTime(DateTime.Now);
    }

    private static async Task SaveAsync(string personId, DateOnly? date, string done)
    {
        try
        {
            await Phone.SetBirthDateAsync(personId, date);
            Snack.Show(done);
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
        }
    }
}

/// <summary>Choosing one of the user's albums — or making a new one — for some photos.</summary>
public static class AlbumPicker
{
    /// <summary>
    /// Adds the photos to an album the user picks, or to a new one they name. Returns what to tell them, or null when
    /// they cancelled; a failure is thrown.
    /// </summary>
    public static async Task<string?> AddAsync(Page page, IReadOnlyList<string> ids)
    {
        var albums = Phone.Db is { } db ? await Task.Run(db.GetAlbums) : [];
        var names = albums.OrderBy(a => a.AlbumName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var create = T("+ Новый альбом…");
        var choice = await page.DisplayActionSheetAsync(T("В какой альбом?"), T("Отмена"), null,
            [create, .. names.Select(a => a.AlbumName)]);
        if (choice == create)
        {
            var name = await AskNameAsync(page);
            if (name is null)
                return null;
            await Phone.CreateAlbumAsync(name, ids);
            return F("Создан альбом «{0}»", name);
        }
        if (names.FirstOrDefault(a => a.AlbumName == choice) is not { } album)
            return null;
        await Phone.ApplyAsync(new LibraryOp(LibraryOp.AlbumAdd, [.. ids], Value: album.Id));
        return F("Добавлено в «{0}»", album.AlbumName) + (Phone.IsOffline ? T(" (уйдёт на сервер при связи)") : "");
    }

    /// <summary>One of the existing albums (uploading shared photos into it); null when cancelled or there are none.</summary>
    public static async Task<AlbumDto?> PickAsync(Page page)
    {
        var albums = Phone.Db is { } db ? await Task.Run(db.GetAlbums) : [];
        if (albums.Count == 0)
        {
            Snack.Show(T("Альбомов пока нет — создайте альбом в Immich или в PhotoDesk на компьютере."));
            return null;
        }
        var names = albums.OrderBy(a => a.AlbumName, StringComparer.CurrentCultureIgnoreCase).ToList();
        var choice = await page.DisplayActionSheetAsync(T("В какой альбом?"), T("Отмена"), null, names.Select(a => a.AlbumName).ToArray());
        return names.FirstOrDefault(a => a.AlbumName == choice);
    }

    /// <summary>A new, empty album (the "+" on the albums tab); null when cancelled.</summary>
    public static async Task<AlbumDto?> CreateAsync(Page page)
    {
        if (await AskNameAsync(page) is not { } name)
            return null;
        try
        {
            return await Phone.CreateAlbumAsync(name, []);
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
            return null;
        }
    }

    private static async Task<string?> AskNameAsync(Page page)
    {
        var name = await page.DisplayPromptAsync(T("Новый альбом"), T("Как назвать альбом?"), T("Создать"), T("Отмена"), T("Например: Лето на даче"));
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }
}

/// <summary>Sending photos out: the files themselves, or a public link to them.</summary>
public static class Sharing
{
    /// <summary>As many as messengers take comfortably at once.</summary>
    public const int MaxFiles = 50;

    /// <summary>The photos as JPEG files (the previews Immich makes, good for messengers), through Android's share sheet.</summary>
    public static async Task FilesAsync(IReadOnlyList<LibraryAsset> assets)
    {
        if (assets.Count > MaxFiles)
        {
            Snack.Show(F("За раз можно отправить до {0} фото — для большего лучше ссылка.", MaxFiles));
            return;
        }
        Snack.Show(F("Готовим {0}…", Core.Ru.Photos(assets.Count)));
        var files = new List<ShareFile>();
        var folder = Path.Combine(FileSystem.CacheDirectory, "share");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(folder))
            File.Delete(file);
        for (var i = 0; i < assets.Count; i++)
        {
            if (await Phone.Media.GetFileAsync(assets[i].Id, MediaKind.Preview) is not { } cached)
                continue;
            var date = assets[i].LocalDateTime.Length >= 10 ? assets[i].LocalDateTime[..10] : "photo";
            var path = Path.Combine(folder, $"{date}_{i + 1:000}.jpg");
            File.Copy(cached, path, true);
            files.Add(new ShareFile(path, "image/jpeg"));
        }
        if (files.Count == 0)
        {
            Snack.Show(T("Фото ещё не загрузились с сервера."));
            return;
        }
        await Share.Default.RequestAsync(new ShareMultipleFilesRequest { Title = T("Фото"), Files = files });
    }

    /// <summary>A public link to the photos: copied, and offered to send.</summary>
    public static async Task LinkAsync(IReadOnlyList<string> ids)
    {
        try
        {
            var url = await Phone.CreateShareLinkAsync(ids);
            await Clipboard.Default.SetTextAsync(url);
            Snack.Show(T("Ссылка скопирована. Кто её получит, увидит эти фото без входа в Immich."));
            await Share.Default.RequestAsync(new ShareTextRequest { Title = T("Ссылка на фото"), Uri = url });
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
        }
    }
}
