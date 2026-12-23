using PhotoDesk.Core;
using System.Runtime.InteropServices.WindowsRuntime;
using PhotoDesk.Core.Editing;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Settings;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

public sealed record FaceCropSource(IReadOnlyList<NormRect> Faces, EditState Edits, int Width, int Height)
{
    public double DisplayAspect
    {
        get
        {
            var crop = Edits.Crop ?? NormRect.Full;
            var aspect = Width * crop.Width / (Height * crop.Height);
            return Edits.Angle is 90 or 270 ? 1 / aspect : aspect;
        }
    }
}

/// <summary>Renders a preview or a full-resolution copy of an Immich photo.</summary>
public static class EnhanceService
{
    /// <summary>The cached preview as pixels, for adjusting on screen.</summary>
    public static async Task<PixelImage?> LoadPreviewAsync(string id)
    {
        var bytes = await AppServices.Media.GetAsync(id, MediaKind.Preview);
        return bytes is null ? null : await DecodeAsync(bytes);
    }

    public static async Task<FaceCropSource> LoadFaceCropSourceAsync(string id, CancellationToken ct)
    {
        var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Для обрезки по лицам нужно подключение к Immich."));
        var facesTask = client.GetFacesAsync(id, ct);
        var stateTask = EditService.GetStateAsync(id, ct);
        await Task.WhenAll(facesTask, stateTask);
        var (edits, width, height) = await stateTask;
        if (edits.HasUnsupported)
            throw new InvalidOperationException(T("Автообрезка недоступна после отражения фото в Immich."));
        return new FaceCropSource(FaceCrop.VisibleFaces(await facesTask, edits), edits, width, height);
    }

    /// <summary>Image bytes → upright pixels.</summary>
    public static async Task<PixelImage> DecodeAsync(byte[] bytes)
    {
        var (image, _, stream) = await DecodeWithDecoderAsync(bytes);
        stream.Dispose();
        return image;
    }

    private static async Task<(PixelImage Image, BitmapDecoder Decoder, InMemoryRandomAccessStream Stream)> DecodeWithDecoderAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            // Upright pixels: the orientation flag is applied here and reset when saving.
            var data = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            int w = (int)decoder.OrientedPixelWidth, h = (int)decoder.OrientedPixelHeight;
            var dpi = (int)Math.Round(decoder.DpiX) is var d and >= 72 ? d : 300;
            return (new PixelImage(data.DetachPixelData(), w, h, dpi), decoder, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The improved image as JPEG. From a JPEG the metadata (camera, place, date…) is carried over and only the
    /// orientation flag is reset, since the pixels are already upright; other formats get a fresh JPEG.
    /// </summary>
    public static async Task<byte[]> EncodeEnhancedAsync(byte[] original, Enhancement enhancement, NormRect? crop = null)
    {
        var (image, decoder, input) = await DecodeWithDecoderAsync(original);
        using var _ = input;
        var improved = await Task.Run(() => PhotoEnhancer.Apply(image, enhancement, crop));
        using var output = new InMemoryRandomAccessStream();
        if (decoder.DecoderInformation.CodecId == BitmapDecoder.JpegDecoderId)
        {
            var encoder = await BitmapEncoder.CreateForTranscodingAsync(output, decoder);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)improved.Width, (uint)improved.Height,
                decoder.DpiX, decoder.DpiY, improved.Bgra);
            await encoder.BitmapProperties.SetPropertiesAsync(new BitmapPropertySet
            {
                ["System.Photo.Orientation"] = new BitmapTypedValue((ushort)1, Windows.Foundation.PropertyType.UInt16),
            });
            await encoder.FlushAsync();
        }
        else
        {
            var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.93, Windows.Foundation.PropertyType.Single) };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)improved.Width, (uint)improved.Height,
                improved.Dpi, improved.Dpi, improved.Bgra);
            await encoder.FlushAsync();
        }
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>Uploads the edit as its own asset and copies its album membership and metadata.</summary>
    public static async Task<(string Id, string Message)> SaveCopyAsync(string id, Enhancement enhancement, NormRect? crop,
        FaceCropSource? cropSource, IProgress<string> status)
    {
        var client = AppServices.Connection.Client ?? throw new InvalidOperationException(T("Нет связи с сервером Immich."));
        var detail = await AppServices.Library.GetAssetDetailAsync(id) ?? throw new InvalidOperationException(T("Не удалось получить сведения о фото."));
        if (detail.Type == "VIDEO")
            throw new InvalidOperationException(T("Видео улучшать нельзя."));

        status.Report(T("Скачиваем оригинал…"));
        // Immich re-renders an edited (cropped/rotated) original without its metadata; an unedited one is taken as is,
        // so the camera, place and date stay inside the file.
        var edits = await client.GetEditsAsync(id);
        if (cropSource is not null && EditState.Parse(edits, cropSource.Width, cropSource.Height) != cropSource.Edits)
            throw new InvalidOperationException(T("Правки в Immich изменились. Откройте редактор заново, чтобы пересчитать рамку."));
        var original = await client.DownloadOriginalBytesAsync(id, edited: edits.Count > 0, CancellationToken.None);
        status.Report(T("Улучшаем в полном разрешении…"));
        byte[] improved;
        try
        {
            improved = await EncodeEnhancedAsync(original, enhancement, crop);
        }
        catch (Exception ex) when (ex is not InvalidOperationException)
        {
            throw new InvalidOperationException(T("Этот формат файла Windows не умеет открыть (например, HEIC без расширения из Microsoft Store или RAW)."), ex);
        }

        var exif = detail.ExifInfo;
        var taken = exif?.DateTimeOriginal ?? detail.LocalDateTime ?? DateTime.Now;
        var name = Path.GetFileNameWithoutExtension(detail.OriginalFileName) + T(" (улучшено).jpg");
        var temp = Path.Combine(SettingsStore.DataDir, "enhance-temp", $"{Guid.NewGuid():N}.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);

        try
        {
            await File.WriteAllBytesAsync(temp, improved);
            File.SetLastWriteTimeUtc(temp, taken.ToUniversalTime());
            status.Report(T("Загружаем в Immich…"));
            var (newId, duplicate) = await client.UploadAssetAsync(temp, name, taken.ToUniversalTime(), taken.ToUniversalTime(),
                detail.IsFavorite, CancellationToken.None);
            if (newId == id)
                throw new InvalidOperationException(T("Immich определил результат как оригинал. Измените настройки, чтобы сохранить копию."));
            if (duplicate)
                return (newId, T("Такая копия уже есть в Immich."));

            status.Report(T("Переносим альбомы и сведения о фото…"));
            var message = T("Копия сохранена в Immich.");
            try
            {
                await Task.WhenAll(
                    client.CopyAlbumsAndFavoriteAsync(id, newId, CancellationToken.None),
                    client.SetMetadataAsync(newId, exif?.DateTimeOriginal, exif?.Latitude, exif?.Longitude,
                        exif?.Description, exif?.Rating, CancellationToken.None));
            }
            catch (Exception ex) when (ex is HttpRequestException or ImmichApiException or TaskCanceledException)
            {
                message = T("Копия сохранена в Immich. Часть сведений о фото не удалось перенести.");
            }

            _ = AppServices.Library.SyncNowAsync();
            return (newId, message);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { }
        }
    }
}
