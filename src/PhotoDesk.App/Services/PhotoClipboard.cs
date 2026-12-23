using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Settings;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// "Скопировать в буфер обмена": the photo goes to the clipboard twice — as a picture (pastes into messengers, Word,
/// editors) and as a file with its own name (pastes into Explorer or as an attachment).
/// Online it is the full-size original (with crop/rotate edits); offline, the cached preview.
/// </summary>
public static class PhotoClipboard
{
    public static async Task CopyAsync(string id)
    {
        byte[]? original = null;
        var name = F("Фото {0}.jpg", id[..8]);
        if (AppServices.Connection.Client is { } client)
        {
            try
            {
                var detail = await AppServices.Library.GetAssetDetailAsync(id);
                if (detail?.OriginalFileName is { Length: > 0 } fileName)
                    name = fileName;
                var hasEdits = (await client.GetEditsAsync(id)).Count > 0;
                original = await client.DownloadOriginalBytesAsync(id, edited: hasEdits, CancellationToken.None);
                if (hasEdits)
                    name = Path.GetFileNameWithoutExtension(name) + ".jpg";
            }
            catch (Exception ex) when (LibraryService.IsNetworkError(ex))
            {
                original = null;
            }
        }

        // The picture: decoded upright (EXIF orientation applied) and re-encoded; HEIC/RAW that Windows cannot decode
        // fall back to the preview.
        var picture = original is null ? null : await UprightJpegAsync(original);
        if (picture is null)
        {
            var preview = await AppServices.Media.GetAsync(id, MediaKind.Preview)
                ?? throw new InvalidOperationException(T("Фото ещё не загружено, а связи с сервером нет."));
            picture = await UprightJpegAsync(preview) ?? preview;
            if (original is null)
            {
                original = preview;
                name = Path.GetFileNameWithoutExtension(name) + ".jpg";
            }
        }

        var folder = Path.Combine(SettingsStore.DataDir, "clipboard");
        if (Directory.Exists(folder))
        {
            foreach (var old in Directory.GetFiles(folder))
            {
                try { File.Delete(old); } catch (IOException) { /* still pasted somewhere */ }
            }
        }
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, string.Concat(name.Split(Path.GetInvalidFileNameChars())));
        await File.WriteAllBytesAsync(path, original ?? picture);

        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(picture.AsBuffer());
        stream.Seek(0);
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        package.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private static async Task<byte[]?> UprightJpegAsync(byte[] bytes)
    {
        try
        {
            using var input = new InMemoryRandomAccessStream();
            await input.WriteAsync(bytes.AsBuffer());
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);
            using var bitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            using var output = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.95, Windows.Foundation.PropertyType.Single) };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetSoftwareBitmap(bitmap);
            await encoder.FlushAsync();
            var result = new byte[output.Size];
            output.Seek(0);
            await output.ReadAsync(result.AsBuffer(), (uint)result.Length, InputStreamOptions.None);
            return result;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Right-click menu for a photo: copy to the clipboard, with a short note when done.</summary>
    public static void ShowMenu(FrameworkElement target, Windows.Foundation.Point at, string id, bool isVideo)
    {
        var copy = new MenuFlyoutItem
        {
            Text = isVideo ? T("Видео нельзя скопировать в буфер") : T("Скопировать в буфер обмена"),
            Icon = new FontIcon { Glyph = "" },
            IsEnabled = !isVideo,
        };
        copy.Click += async (_, _) =>
        {
            var root = target.XamlRoot;
            Toast(root, T("Копируем фото…"), 0);
            try
            {
                await CopyAsync(id);
                Toast(root, T("Фото скопировано — вставьте его (Ctrl+V) в сообщение, документ или папку"), 2600);
            }
            catch (Exception ex)
            {
                Toast(root, T("Не удалось скопировать: ") + ex.Message, 4000);
            }
        };
        var menu = new MenuFlyout();
        menu.Items.Add(copy);
        menu.ShowAt(target, at);
    }

    private static Popup? _toast;

    /// <summary>A short note at the bottom of the window; <paramref name="ms"/> = 0 keeps it until the next one.</summary>
    public static void Toast(XamlRoot root, string text, int ms)
    {
        _toast?.SetValue(Popup.IsOpenProperty, false);
        var border = new Border
        {
            Background = (Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 10, 16, 10),
            Child = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 },
        };
        var popup = new Popup { XamlRoot = root, Child = border, IsLightDismissEnabled = false };
        if (root.Content is FrameworkElement content)
            popup.RequestedTheme = content.ActualTheme;
        border.Loaded += (_, _) =>
        {
            popup.HorizontalOffset = (root.Size.Width - border.ActualWidth) / 2;
            popup.VerticalOffset = root.Size.Height - border.ActualHeight - 36;
        };
        _toast = popup;
        popup.IsOpen = true;
        if (ms > 0)
        {
            var timer = root.Content.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(ms);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => popup.IsOpen = false;
            timer.Start();
        }
    }
}
