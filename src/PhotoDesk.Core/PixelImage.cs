namespace PhotoDesk.Core;

/// <summary>A BGRA image in memory (4 bytes per pixel, rows without padding).</summary>
public sealed record PixelImage(byte[] Bgra, int Width, int Height, int Dpi);

