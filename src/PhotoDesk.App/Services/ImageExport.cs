using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace PhotoDesk.Services;

internal static class ImageExport
{
    public static async Task<(byte[] Bgra, int Width, int Height)> RenderAsync(UIElement card, int width, int height)
    {
        var rtb = new RenderTargetBitmap();
        await rtb.RenderAsync(card, width, height);
        var pixels = (await rtb.GetPixelsAsync()).ToArray();
        return (pixels, rtb.PixelWidth, rtb.PixelHeight);
    }

    public static async Task<byte[]> EncodeAsync((byte[] Bgra, int Width, int Height) image, bool jpeg)
    {
        using var stream = new InMemoryRandomAccessStream();
        var options = jpeg ? new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.95, Windows.Foundation.PropertyType.Single) } : null;
        var encoder = options is null
            ? await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream)
            : await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, jpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Premultiplied,
            (uint)image.Width, (uint)image.Height, 96, 96, image.Bgra);
        await encoder.FlushAsync();
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    public static async Task CopyToClipboardAsync((byte[] Bgra, int Width, int Height) image)
    {
        var png = await EncodeAsync(image, jpeg: false);
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        var package = new DataPackage();
        package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }
}
