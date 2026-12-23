using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core.Settings;
using PhotoDesk.Core.Upload;
using PhotoDesk.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

public sealed partial class UploadPage : Page
{
    private const int QueueRows = 300;

    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;

    private DateTime _queueRefreshed = DateTime.MinValue;
    private List<(string? Id, string Name)> _albums = [];

    public UploadPage()
    {
        InitializeComponent();
        AppServices.Upload.Updated += Render;
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        await LoadAlbumsAsync();
        Render();
        if (e.Parameter is UploadArgs { Paths.Count: > 0 } args)
            await AddAsync(args.Paths);
    }

    private async Task LoadAlbumsAsync()
    {
        var albums = await AppServices.Library.GetAlbumsAsync();
        _albums = [(null, T("Без альбома")), .. albums.Where(a => !a.Shared).OrderBy(a => a.AlbumName).Select(a => ((string?)a.Id, a.AlbumName))];
        AlbumBox.ItemsSource = _albums.Select(a => a.Name).ToList();
        AlbumBox.SelectedIndex = 0;
    }

    // ---- Adding files ----

    private async Task AddAsync(IReadOnlyList<string> paths)
    {
        MessageText.Text = T("Ищем фото и видео…");
        var added = await AppServices.Upload.AddManualAsync(paths);
        if (added == 0)
            MessageText.Text = T("Новых файлов не найдено: всё выбранное уже в очереди или уже загружено.");
    }

    private async void PickFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in UploadEngine.Extensions) picker.FileTypeFilter.Add(ext);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0)
            await AddAsync(files.Select(f => f.Path).ToList());
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFolderAsync() is { } folder)
            await AddAsync([folder]);
    }

    private static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.Window));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = T("Загрузить в Immich");
            e.Handled = true;
        }
    }

    private async void Page_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
            return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        var items = await e.DataView.GetStorageItemsAsync();
        deferral.Complete();
        await AddAsync(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
    }

    // ---- Confirmation ----

    private string? SelectedAlbumId => AlbumBox.SelectedIndex > 0 ? _albums[AlbumBox.SelectedIndex].Id : null;

    private async void Confirm_Click(object sender, RoutedEventArgs e) => await AppServices.Upload.ConfirmAsync(SelectedAlbumId);

    private async void CancelWaiting_Click(object sender, RoutedEventArgs e) => await AppServices.Upload.CancelWaitingAsync();

    // ---- Live status ----

    private void Render()
    {
        var service = AppServices.Upload;
        var p = service.Progress.Snapshot();
        var running = service.IsRunning;

        StateText.Text = running ? service.Pause.IsPaused ? T("⏸ На паузе") : T("Идёт работа…")
            : p.AwaitingConfirmation > 0 ? T("Ждёт подтверждения") : T("Готово");
        PhaseText.Text = p.Phase switch
        {
            UploadPhase.Preparing => T("Проверка файлов"),
            UploadPhase.Uploading => T("Загрузка"),
            UploadPhase.WaitingForConfirmation => T("Проверка завершена"),
            UploadPhase.Done => T("Загрузка завершена"),
            UploadPhase.Stopped => T("Остановлено"),
            UploadPhase.Failed => T("Не удалось"),
            _ => T("Нет активной загрузки"),
        };
        MessageText.Text = p.Message.Length > 0 ? p.Message : T("Добавьте файлы или папки.");

        ConfirmCard.Visibility = Ui.Visible(!running && p.AwaitingConfirmation > 0);
        if (p.AwaitingConfirmation > 0)
        {
            var checkedTotal = p.Hashed;
            ConfirmText.Text = F("Проверено файлов: {0:N0}. Уже есть в Immich: {1:N0}", checkedTotal, p.Duplicates)
                               + (p.Unsupported > 0 ? F(", не поддерживаются: {0:N0}", p.Unsupported) : "")
                               + F(".\nНовых к загрузке: {0:N0} ({1}).", p.AwaitingConfirmation, Size(p.AwaitingBytes));
            ConfirmButtonText.Text = F("Загрузить {0}", Core.Ru.Photos(p.AwaitingConfirmation));
        }

        PauseButton.Visibility = StopButton.Visibility = Ui.Visible(running);
        PauseIcon.Glyph = service.Pause.IsPaused ? "" : "";
        PauseText.Text = service.Pause.IsPaused ? T("Продолжить") : T("Пауза");
        RetryButton.Visibility = Ui.Visible(!running && p.Failed > 0);

        Bar.IsIndeterminate = running && p.Phase == UploadPhase.Preparing;
        Bar.ShowPaused = service.Pause.IsPaused;
        Bar.Value = p.BytesToSend > 0 ? Math.Min(1, (double)p.BytesSent / p.BytesToSend) : p.Phase == UploadPhase.Done ? 1 : 0;
        FilesValue.Text = p.ToUpload > 0 ? $"{p.Uploaded:N0} / {p.ToUpload:N0}" : p.Phase == UploadPhase.Preparing ? $"{p.Hashed:N0} / {p.ToPrepare:N0}" : "—";
        BytesValue.Text = Size(p.BytesSent);
        BytesLabel.Text = p.BytesToSend > 0 ? F("из {0}", Size(p.BytesToSend)) : T("отправлено");
        SpeedValue.Text = running && p.Phase == UploadPhase.Uploading ? F("{0:0.0} МБ/с", service.AverageSpeed(3)) : "—";
        EtaValue.Text = running && service.Remaining is { } left ? Duration(left) : "—";
        DupValue.Text = p.Duplicates.ToString("N0", RuCulture);
        ErrValue.Text = p.Failed.ToString("N0", RuCulture);
        CurrentText.Text = p.CurrentFile is { } f ? T("Сейчас: ") + f : "";
        SpeedChart.Draw(service.SpeedHistory, UploadService.SpeedHistorySeconds);

        ErrorsExpander.Visibility = Ui.Visible(p.RecentErrors.Length > 0);
        ErrorsExpander.Header = F("Ошибки ({0})", p.Failed);
        ErrorsList.ItemsSource = p.RecentErrors.Reverse().Select(e => new TextBlock { Text = e, TextWrapping = TextWrapping.Wrap, FontSize = 12 }).ToList();

        if (DateTime.UtcNow - _queueRefreshed > TimeSpan.FromSeconds(2) || !running)
            _ = RefreshQueueAsync();
    }

    private async Task RefreshQueueAsync()
    {
        _queueRefreshed = DateTime.UtcNow;
        var items = await Task.Run(() => AppServices.Upload.Store.Get());
        // Active first, then the most recent finished ones.
        var rows = items.Where(i => i.State is UploadState.Pending or UploadState.Ready or UploadState.Uploading or UploadState.Failed)
            .Concat(items.Where(i => i.State is UploadState.Done or UploadState.Duplicate or UploadState.Unsupported).OrderByDescending(i => i.Id))
            .Take(QueueRows)
            .Select(i => new QueueRow(i))
            .ToList();
        QueueList.ItemsSource = rows;
        QueueEmpty.Visibility = Ui.Visible(rows.Count == 0);
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (AppServices.Upload.Pause.IsPaused) AppServices.Upload.ResumeJob();
        else AppServices.Upload.PauseJob();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => AppServices.Upload.Stop();

    private async void Retry_Click(object sender, RoutedEventArgs e) => await AppServices.Upload.RetryFailedAsync();

    private async void ClearFinished_Click(object sender, RoutedEventArgs e)
    {
        await Task.Run(AppServices.Upload.Store.ClearFinished);
        await RefreshQueueAsync();
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => F("{0:0.0} ГБ", bytes / (double)(1L << 30)),
        >= 10L << 20 => F("{0:0} МБ", bytes / (double)(1L << 20)),
        >= 1L << 20 => F("{0:0.0} МБ", bytes / (double)(1L << 20)),
        > 0 => F("{0:0} КБ", Math.Max(1, bytes >> 10)),
        _ => T("0 МБ"),
    };
    private static string Duration(TimeSpan t) => t.TotalHours >= 1
        ? F("{0} ч {1} мин", (int)t.TotalHours, t.Minutes)
        : t.TotalMinutes >= 1 ? F("{0} мин", (int)t.TotalMinutes) : F("{0} с", Math.Max(1, (int)t.TotalSeconds));

    /// <summary>One line of the queue (plain properties for classic bindings).</summary>
    public sealed class QueueRow(UploadItem item)
    {
        public string Name { get; } = Path.GetFileName(item.Path);
        public string Folder { get; } = Path.GetDirectoryName(item.Path) ?? "";
        public string Glyph { get; } = item.State switch
        {
            UploadState.Done => "",
            UploadState.Duplicate => "",
            UploadState.Failed or UploadState.Unsupported => "",
            UploadState.Uploading => "",
            _ => "",
        };
        public string Status { get; } = item.State switch
        {
            UploadState.Pending => T("проверка"),
            UploadState.Ready => item.Confirmed ? T("в очереди") : T("ждёт подтверждения"),
            UploadState.Uploading => T("загружается"),
            UploadState.Done => T("загружено"),
            UploadState.Duplicate => T("уже в Immich"),
            UploadState.Unsupported => T("формат не поддерживается"),
            _ => T("ошибка: ") + item.Error,
        } + " · " + Size(item.Size);
    }
}

/// <summary>Opens the upload page and adds these files/folders.</summary>
public sealed record UploadArgs(IReadOnlyList<string> Paths);
