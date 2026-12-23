using System.Security.Cryptography;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A shared file on the upload screen.</summary>
public sealed class SharedItem(SharedFile file) : Item
{
    public SharedFile File { get; } = file;
    public ImageSource? Photo => File.IsVideo ? null : ImageSource.FromFile(File.Path);
    public bool IsVideo => File.IsVideo;
}

/// <summary>
/// Photos and videos shared from another app ("Поделиться → PhotoDesk"): a look at them, an album if wanted,
/// and the upload to Immich. What the server already has is not sent again.
/// </summary>
public sealed class SharePage : ContentPage
{
    private readonly List<SharedFile> _files;
    private readonly Label _status = Ui.Text("", TextSize.Small, muted: true);
    private readonly Button _upload = Ui.Primary(T("Загрузить в Immich"));
    private readonly Button _album = Ui.Secondary(T("Добавить в альбом: нет"));
    private AlbumDto? _target;
    private bool _busy;
    private bool _done;

    public SharePage(List<SharedFile> files, int skipped, int unreadable)
    {
        _files = files;
        Title = T("Загрузка в Immich");
        var photos = files.Count(f => !f.IsVideo);
        var videos = files.Count - photos;
        var what = string.Join(T(" и "), new[] { photos > 0 ? Core.Ru.Photos(photos) : null, videos > 0 ? Core.Ru.Videos(videos) : null }.Where(s => s is not null));
        var notes = (skipped > 0 ? F(" Пропущено файлов другого типа: {0}.", skipped) : "")
            + (unreadable > 0 ? F(" Не удалось прочитать: {0} — приложение, из которого их отправили, не дало к ним доступ.", unreadable) : "");
        _status.Text = files.Count > 0 ? F("Пришло {0}.", what) + notes
            : unreadable > 0 ? T("Присланные файлы не удалось прочитать — приложение, из которого их отправили, не дало к ним доступ. Попробуйте поделиться из «Галереи» или «Файлов».")
            : T("Среди присланного нет фото или видео — загружать нечего.");

        var grid = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemsLayout = new GridItemsLayout(3, ItemsLayoutOrientation.Vertical) { HorizontalItemSpacing = 4, VerticalItemSpacing = 4 },
            ItemsSource = files.Select(f => new SharedItem(f)).ToList(),
            ItemTemplate = new DataTemplate(() =>
            {
                var image = new Image { Aspect = Aspect.AspectFill, HeightRequest = 116 };
                image.SetBinding(Image.SourceProperty, nameof(SharedItem.Photo));
                var play = new Image { Source = "ic_play_w.png", WidthRequest = 36, HeightRequest = 36, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
                play.SetBinding(IsVisibleProperty, nameof(SharedItem.IsVideo));
                var tile = new Grid { HeightRequest = 116, Children = { image, play } }.Also(Ui.Placeholder);
                return tile;
            }),
        };

        _album.Clicked += async (_, _) =>
        {
            var choice = await DisplayActionSheetAsync(T("Альбом"), T("Отмена"), null, T("Выбрать альбом…"), T("Без альбома"));
            if (choice == T("Без альбома"))
                _target = null;
            else if (choice == T("Выбрать альбом…") && await AlbumPicker.PickAsync(this) is { } album)
                _target = album;
            _album.Text = _target is null ? T("Добавить в альбом: нет") : F("Добавить в альбом: {0}", _target.AlbumName);
        };
        _upload.IsEnabled = files.Count > 0;
        _upload.Clicked += async (_, _) =>
        {
            if (_done)
                await CloseAsync();
            else
                await UploadAsync();
        };
        var cancel = new ToolbarItem { Text = T("Закрыть") };
        cancel.Clicked += async (_, _) =>
        {
            if (!_busy)
                await CloseAsync();
        };
        ToolbarItems.Add(cancel);

        var layout = new Grid
        {
            Padding = new Thickness(12, 8, 12, 16),
            RowSpacing = 10,
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
        };
        layout.Add(_status);
        layout.Add(grid, 0, 1);
        layout.Add(_album, 0, 2);
        layout.Add(_upload, 0, 3);
        Content = layout;
    }

    /// <summary>Android back while uploading: the upload goes on, the screen stays.</summary>
    protected override bool OnBackButtonPressed()
    {
        if (!_busy)
            _ = CloseAsync();
        return true;
    }

    private async Task UploadAsync()
    {
        if (Phone.IsDemo)
        {
            Snack.Show(T("В демо-режиме загрузка не работает."));
            return;
        }
        _busy = true;
        _upload.IsEnabled = _album.IsEnabled = false;
        int uploaded = 0, already = 0, failed = 0;
        var ids = new List<string>();
        try
        {
            _status.Text = T("Подключаемся к серверу…");
            if (Phone.Connection.Client is null && await Phone.ConnectAsync() is { } error)
            {
                _status.Text = T("Нет связи с сервером Immich: ") + error + T(" Попробуйте ещё раз, когда появится связь.");
                return;
            }
            var client = Phone.Connection.Client!;
            for (var i = 0; i < _files.Count; i++)
            {
                var file = _files[i];
                _status.Text = F("Загружаем {0} из {1}…", i + 1, _files.Count);
                try
                {
                    var id = await Task.Run(async () =>
                    {
                        string sha1;
                        await using (var stream = File.OpenRead(file.Path))
                            sha1 = Convert.ToBase64String(await SHA1.HashDataAsync(stream));
                        var check = (await client.CheckUploadsAsync([(file.Path, sha1)], CancellationToken.None)).FirstOrDefault();
                        if (check is { Accept: false })
                            return (check.ExistingAssetId, false);
                        var (newId, duplicate) = await client.UploadAssetAsync(file.Path, file.Name, file.Taken, file.Taken, false, CancellationToken.None);
                        return ((string?)newId, !duplicate);
                    });
                    if (id.Item2) uploaded++;
                    else already++;
                    if (id.Item1 is { } assetId)
                        ids.Add(assetId);
                }
                catch (Exception ex) when (Phone.IsNetworkError(ex))
                {
                    Phone.Connection.Disconnect();
                    _status.Text = F("Связь прервалась: загружено {0} из {1}. Поделитесь остальными ещё раз, когда появится связь.", Core.Ru.Photos(uploaded), _files.Count);
                    return;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
            var albumNote = "";
            if (_target is { } album && ids.Count > 0)
            {
                try
                {
                    await client.AddToAlbumAsync(album.Id, ids);
                    albumNote = F(" Добавлено в альбом «{0}».", album.AlbumName);
                }
                catch (Exception)
                {
                    albumNote = F(" В альбом «{0}» добавить не получилось — это можно сделать позже.", album.AlbumName);
                }
            }
            var line = uploaded > 0 ? F("Загружено: {0}.", uploaded) : T("Новых файлов нет.");
            if (already > 0)
                line += F(" Уже были в Immich: {0}.", already);
            if (failed > 0)
                line += F(" Не получилось: {0}.", failed);
            _status.Text = line + albumNote;
            _done = true;
            _upload.Text = T("Готово");
            if (uploaded > 0 || albumNote.Length > 0)
                _ = Phone.SyncAsync();
        }
        finally
        {
            _busy = false;
            _upload.IsEnabled = true;
            _album.IsEnabled = !_done;
        }
    }

    private async Task CloseAsync()
    {
        foreach (var folder in _files.Select(f => Path.GetDirectoryName(f.Path)).Distinct())
        {
            try { if (folder is not null) Directory.Delete(folder, true); }
            catch (Exception) { /* the cache is cleared by Android anyway */ }
        }
        await Navigation.PopModalAsync();
    }
}
