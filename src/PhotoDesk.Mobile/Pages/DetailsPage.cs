using System.Globalization;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Library;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// About one photo: when, where, which camera, the description — and changing them: the date typed by hand
/// ("12.06.1987", "июнь 1987" or just "1987"), the description, adding the photo to an album.
/// </summary>
public sealed class DetailsPage : ContentPage
{
    private static CultureInfo Ru => Core.Lang.Culture;

    private readonly string _id;
    private readonly VerticalStackLayout _rows = new() { Spacing = 14 };
    private readonly Editor _description = new() { Placeholder = T("Добавить описание…"), AutoSize = EditorAutoSizeOption.TextChanges, FontSize = TextSize.Body };
    private AssetDetailDto? _detail;
    private string _savedDescription = "";

    /// <summary>The photo's date changed (the new library record).</summary>
    public event Action<LibraryAsset>? Changed;

    public DetailsPage(string assetId)
    {
        _id = assetId;
        Title = T("О фото");
        Shell.SetTabBarIsVisible(this, false);
        _description.Unfocused += async (_, _) => await SaveDescriptionAsync();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(16, 8, 16, 24),
                Spacing = 14,
                Children = { _rows, Ui.Card(_description) },
            },
        };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        AssetDetailDto? detail = null;
        try
        {
            detail = Phone.Connection.Client is { } client && !Phone.IsDemo
                ? await client.GetAssetAsync(_id, CancellationToken.None)
                : null;
        }
        catch (Exception ex) when (Phone.IsNetworkError(ex))
        {
            Phone.Connection.Disconnect();
        }
        detail ??= Phone.Db is { } db ? await Task.Run(() => db.GetAssetDetail(_id)) : null;
        _detail = detail;
        _rows.Children.Clear();
        if (detail is null)
        {
            _rows.Add(Ui.Text(T("Сведения о фото не загрузились."), TextSize.Body, muted: true));
            return;
        }

        var taken = detail.ExifInfo?.DateTimeOriginal is { } original ? original.ToLocalTime() : detail.LocalDateTime;
        var dateRow = Row(taken is { } t ? Capitalize(t.ToString("dddd, d MMMM yyyy, HH:mm", Ru)) : T("Дата неизвестна"), T("Изменить дату"));
        dateRow.Tapped += async () => await EditDateAsync(taken);
        _rows.Add(dateRow.View);

        var exif = detail.ExifInfo;
        var size = exif?.ExifImageWidth is { } w && exif.ExifImageHeight is { } h ? $"{w} × {h}" : "";
        _rows.Add(Row(detail.OriginalFileName, size).View);
        if (exif?.Make is { Length: > 0 } || exif?.Model is { Length: > 0 })
            _rows.Add(Row($"{exif.Make} {exif.Model}".Trim(), exif.LensModel ?? "").View);
        var place = string.Join(", ", new[] { exif?.City, exif?.Country }.Where(s => !string.IsNullOrEmpty(s)));
        if (place.Length > 0)
            _rows.Add(Row(place, "").View);
        if (detail.People.Count > 0)
            _rows.Add(Row(string.Join(", ", detail.People.Where(p => p.Name.Length > 0).Select(p => p.Name)), T("Люди на фото")).View);

        var album = Row(T("Добавить в альбом"), "");
        album.Tapped += async () => await AddToAlbumAsync();
        _rows.Add(album.View);

        _savedDescription = exif?.Description ?? "";
        _description.Text = _savedDescription;
    }

    private sealed class DetailRow(View view)
    {
        public View View { get; } = view;
        public event Func<Task>? Tapped;
        public Task Tap() => Tapped?.Invoke() ?? Task.CompletedTask;
    }

    private static DetailRow Row(string title, string subtitle)
    {
        var stack = new VerticalStackLayout { Spacing = 2, Children = { Ui.Text(title, TextSize.Body) } };
        if (subtitle.Length > 0)
            stack.Add(Ui.Text(subtitle, TextSize.Small, muted: true));
        var row = new DetailRow(Ui.Card(stack));
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await row.Tap();
        row.View.GestureRecognizers.Add(tap);
        return row;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Ru) + s[1..];

    // ---- Date ----

    private async Task EditDateAsync(DateTime? current)
    {
        var shown = current is { } c ? c.ToString("dd.MM.yyyy", Ru) : "";
        var text = await DisplayPromptAsync(T("Дата снимка"),
            T("Например: 12.06.1987, 06.1987, «июнь 1987» или просто 1987. Время можно дописать: 12.06.1987 14:30."),
            T("Сохранить"), T("Отмена"), "12.06.1987", initialValue: shown, keyboard: Keyboard.Text);
        if (text is null)
            return;
        var parts = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // "12.06.1987 14:30": the last word is the time when it looks like one.
        var time = parts.Length > 1 && parts[^1].Contains(':') ? parts[^1] : "";
        var date = time.Length > 0 ? string.Join(' ', parts[..^1]) : text.Trim();
        if (!TypedDate.TryParse(date, time, out var value, out var precision))
        {
            await DisplayAlertAsync(T("Дата снимка"), F("Не понял дату «{0}». Напишите, например, 12.06.1987 или 1987.", text), T("Понятно"));
            return;
        }
        if (Phone.IsDemo)
        {
            Snack.Show(T("В демо-режиме даты не меняются."));
            return;
        }
        if (Phone.Connection.Client is not { } client)
        {
            Snack.Show(T("Дату можно поменять при связи с сервером."));
            return;
        }
        var taken = new DateTimeOffset(value, TimeZoneInfo.Local.GetUtcOffset(value));
        try
        {
            await client.SetDateTakenAsync(_id, taken, CancellationToken.None);
            if (Phone.Db is { } db)
                await Task.Run(() => db.SetDateTaken(_id, taken));
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
            return;
        }
        if (Phone.Db is { } library && (await Task.Run(() => library.GetAssets([_id]))).FirstOrDefault() is { } updated)
            Changed?.Invoke(updated);
        Phone.NotifyLibraryChanged();
        Snack.Show(T("Дата сохранена: ") + TypedDate.Format(value, precision));
        await LoadAsync();
    }

    // ---- Description ----

    private async Task SaveDescriptionAsync()
    {
        var text = (_description.Text ?? "").Trim();
        if (text == _savedDescription || _detail is null)
            return;
        if (Phone.IsDemo || Phone.Connection.Client is not { } client)
        {
            Snack.Show(Phone.IsDemo ? T("В демо-режиме описание не сохраняется.") : T("Описание сохраняется при связи с сервером."));
            _description.Text = _savedDescription;
            return;
        }
        try
        {
            await client.SetDescriptionAsync(_id, text, CancellationToken.None);
            if (Phone.Db is { } db)
                await Task.Run(() => db.SetDescription(_id, text));
            _savedDescription = text;
        }
        catch (Exception ex)
        {
            Snack.Problem(ex, SaveDescriptionAsync);
        }
    }

    // ---- Album ----

    private async Task AddToAlbumAsync()
    {
        try
        {
            if (await AlbumPicker.AddAsync(this, [_id]) is { } done)
                Snack.Show(done);
        }
        catch (Exception ex)
        {
            Snack.Problem(ex);
        }
    }
}
