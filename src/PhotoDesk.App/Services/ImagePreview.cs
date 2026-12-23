using PhotoDesk.Core;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PhotoDesk.Services;

internal static class ImagePreview
{
    public static async Task<ImageSource> ToImageSourceAsync(PixelImage image, int maxSide = 0)
    {
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(image.Bgra.AsBuffer(), BitmapPixelFormat.Bgra8, image.Width, image.Height, BitmapAlphaMode.Ignore);
        var shown = bitmap;
        if (maxSide > 0 && Math.Max(image.Width, image.Height) > maxSide)
        {
            var scale = maxSide / (double)Math.Max(image.Width, image.Height);
            shown = await ResizeAsync(bitmap, (uint)(image.Width * scale), (uint)(image.Height * scale));
        }
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(SoftwareBitmap.Convert(shown, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied));
        return source;
    }

    private static async Task<SoftwareBitmap> ResizeAsync(SoftwareBitmap bitmap, uint width, uint height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, stream);
        encoder.SetSoftwareBitmap(bitmap);
        encoder.BitmapTransform.ScaledWidth = width;
        encoder.BitmapTransform.ScaledHeight = height;
        encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        await encoder.FlushAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
    }
}
