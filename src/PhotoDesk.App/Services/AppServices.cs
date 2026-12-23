using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PhotoDesk.Core.Cache;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Settings;
using Windows.Storage.Streams;

namespace PhotoDesk.Services;

public static class AppServices
{
    public static SettingsStore Settings { get; } = new();

    public static ConnectionManager Connection { get; } = new();

    public static MediaCache Media { get; } =
        new(Path.Combine(SettingsStore.DataDir, "cache"), () => Connection.Client)
        {
            // Immich thumbnails are WebP; the Windows codec is missing on some systems and too old on others (it fails
            // on the VP8X files of Immich 3 with WINCODEC_ERR_COMPONENTNOTFOUND), so the program always decodes WebP itself.
            Convert = WebPSupport.ToDecodable,
            Log = App.Log,
        };

    public static LibraryService Library { get; } = new();


    public static UploadService Upload { get; } = new();

    /// <summary>Streams Immich videos to the media player (adds the session header the player cannot).</summary>
    public static PhotoDesk.Core.Immich.VideoProxy Videos { get; } = new(() => Connection.Client);

    /// <summary>Raised after favorites change anywhere (e.g. in the viewer) so open timelines can update their tiles.</summary>
    public static event Action<IReadOnlyCollection<string>, bool>? FavoritesChanged;

    public static void NotifyFavoritesChanged(IReadOnlyCollection<string> ids, bool isFavorite) =>
        FavoritesChanged?.Invoke(ids, isFavorite);
}

public static class ImageLoader
{
    /// <summary>Decodes an Immich thumbhash (base64) into a tiny blurred bitmap. Must be called on the UI thread.</summary>
    public static ImageSource? FromThumbHash(string? base64)
    {
        if (string.IsNullOrEmpty(base64))
            return null;
        try
        {
            var (w, h, rgba) = Core.ThumbHash.ToRgba(Convert.FromBase64String(base64));
            // WriteableBitmap expects premultiplied BGRA.
            var bgra = new byte[rgba.Length];
            for (var i = 0; i < rgba.Length; i += 4)
            {
                var a = rgba[i + 3];
                bgra[i] = (byte)(rgba[i + 2] * a / 255);
                bgra[i + 1] = (byte)(rgba[i + 1] * a / 255);
                bgra[i + 2] = (byte)(rgba[i] * a / 255);
                bgra[i + 3] = a;
            }
            var bitmap = new WriteableBitmap(w, h);
            using (var stream = bitmap.PixelBuffer.AsStream())
                stream.Write(bgra, 0, bgra.Length);
            bitmap.Invalidate();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Decodes image bytes rotated clockwise by <paramref name="angle"/> (0/90/180/270); returns the pixel size too.</summary>
    public static async Task<(ImageSource Image, int Width, int Height)?> FromBytesRotatedAsync(byte[]? data, int angle)
    {
        if (data is null || data.Length == 0)
            return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(data.AsBuffer());
            stream.Seek(0);
            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            var transform = new Windows.Graphics.Imaging.BitmapTransform
            {
                Rotation = angle switch
                {
                    90 => Windows.Graphics.Imaging.BitmapRotation.Clockwise90Degrees,
                    180 => Windows.Graphics.Imaging.BitmapRotation.Clockwise180Degrees,
                    270 => Windows.Graphics.Imaging.BitmapRotation.Clockwise270Degrees,
                    _ => Windows.Graphics.Imaging.BitmapRotation.None,
                },
            };
            var bitmap = await decoder.GetSoftwareBitmapAsync(
                Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                transform, Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation,
                Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
            var source = new SoftwareBitmapSource();
            await source.SetBitmapAsync(bitmap);
            return (source, bitmap.PixelWidth, bitmap.PixelHeight);
        }
        catch (Exception ex)
        {
            DecodeFailed(data, ex);
            return null;
        }
    }

    private static int _decodeFailures;

    private static void DecodeFailed(byte[] data, Exception ex)
    {
        if (Interlocked.Increment(ref _decodeFailures) <= 10)
            App.Log($"Image decode: 0x{ex.HResult:X8}");
    }

    /// <summary>Decodes image bytes into a BitmapImage. Must be called on the UI thread.</summary>
    public static async Task<BitmapImage?> FromBytesAsync(byte[]? data, int decodeWidth = 0)
    {
        if (data is null || data.Length == 0)
            return null;

        var bitmap = new BitmapImage();
        if (decodeWidth > 0)
            bitmap.DecodePixelWidth = decodeWidth;

        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(data.AsBuffer());
        stream.Seek(0);
        try
        {
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception ex)
        {
            DecodeFailed(data, ex);
            return null;
        }
    }
}
