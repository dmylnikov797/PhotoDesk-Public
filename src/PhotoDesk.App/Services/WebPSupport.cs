using SkiaSharp;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// Immich sends its thumbnails as WebP. Windows decodes WebP only with the "WebP Image Extensions" from the Store,
/// which stripped-down systems (LTSC, no Store) lack, and old versions of it fail on the VP8X files of Immich 3 —
/// there every tile stays blurred. So the built-in decoder (libwebp inside SkiaSharp) always turns WebP into JPEG/PNG
/// before the picture reaches the system.
/// </summary>
public static class WebPSupport
{
    /// <summary>True when Windows itself can decode WebP. PHOTODESK_NO_SYSTEM_WEBP=1 pretends it cannot (for testing).</summary>
    public static bool SystemDecodes { get; } = DetectSystemCodec();

    private static bool DetectSystemCodec()
    {
        if (Environment.GetEnvironmentVariable("PHOTODESK_NO_SYSTEM_WEBP") == "1")
            return false;
        try
        {
            return Windows.Graphics.Imaging.BitmapDecoder.GetDecoderInformationEnumerator()
                .Any(i => i.FileExtensions.Any(e => e.Equals(".webp", StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool IsWebP(byte[] b) =>
        b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F'
        && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P';

    /// <summary>The picture as JPEG (or PNG when it has transparency), or null when it is not WebP.</summary>
    public static byte[]? ToDecodable(byte[] bytes)
    {
        if (!IsWebP(bytes))
            return null;
        using var image = SKImage.FromEncodedData(bytes) ?? throw new InvalidDataException(T("WebP не читается"));
        var opaque = image.AlphaType == SKAlphaType.Opaque;
        using var data = image.Encode(opaque ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 92);
        return data.ToArray();
    }
}
