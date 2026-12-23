
namespace PhotoDesk.Core.Editing;

/// <summary>
/// What to do to a photo. The automatic steps measure the photo itself; the sliders are -1…+1 (0 = unchanged),
/// sharpness 0…1.
/// </summary>
public sealed record Enhancement
{
    public bool RemoveDust { get; init; }
    /// <summary>Faded prints: each colour channel stretched on its own (removes a red/green cast) and balanced to grey.</summary>
    public bool AutoColor { get; init; }
    /// <summary>Black point and white point back where they belong.</summary>
    public bool AutoContrast { get; init; }
    public double Exposure { get; init; }
    public double Contrast { get; init; }
    public double Highlights { get; init; }
    public double Shadows { get; init; }
    public double Saturation { get; init; }
    public double Temperature { get; init; }
    public double Tint { get; init; }
    public double Sharpness { get; init; }

    /// <summary>The usual fix for an old print: colour, contrast, dust, a little sharpness and saturation.</summary>
    public static Enhancement Auto { get; } = new()
    {
        RemoveDust = true, AutoColor = true, AutoContrast = true, Saturation = 0.1, Sharpness = 0.35,
    };

    public bool IsIdentity => this == new Enhancement();
}

/// <summary>
/// Photo enhancement on BGRA pixels, in this order: dust → auto colour → auto contrast → tone (exposure, contrast,
/// highlights, shadows) → white balance (temperature, tint) → saturation → sharpening. Colour and tone are lookup
/// tables built from the photo's statistics, so they are fast even on a 600-dpi scan.
/// </summary>
public static class PhotoEnhancer
{
    /// <summary>Suggests a restrained correction for a camera photo using luminance and near-neutral midtones.</summary>
    public static Enhancement SuggestCorrection(PixelImage image)
    {
        var histogram = new int[256];
        int samples = 0, neutral = 0, red = 0, green = 0, blue = 0;
        var stride = Math.Max(1, image.Bgra.Length / 4 / 20_000) * 4;
        for (var i = 0; i < image.Bgra.Length; i += stride)
        {
            int b = image.Bgra[i], g = image.Bgra[i + 1], r = image.Bgra[i + 2];
            var light = (29 * b + 150 * g + 77 * r) / 256;
            histogram[light]++;
            samples++;
            if (light is < 65 or > 205 || Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > light * 0.2)
                continue;
            neutral++;
            red += r;
            green += g;
            blue += b;
        }

        int Percentile(double fraction)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling(samples * fraction));
            for (var i = 0; i < histogram.Length; i++)
                if ((remaining -= histogram[i]) <= 0)
                    return i;
            return 0;
        }

        var midtone = Percentile(0.5);
        var highlight = Percentile(0.98);
        var exposure = Math.Clamp(Math.Log2(112.0 / Math.Max(1, midtone)) * 0.55, -0.22, 0.40);
        if (exposure > 0)
            exposure = Math.Min(exposure, Math.Max(0, Math.Log2(246.0 / Math.Max(1, highlight))));

        var neutralLevel = (red + green + blue) / 3.0;
        var haveNeutral = neutral >= Math.Max(12, samples / 20);
        return new Enhancement
        {
            Exposure = Math.Round(exposure, 2),
            Shadows = Math.Round(Math.Clamp((95 - midtone) / 300.0, 0, 0.22), 2),
            Temperature = haveNeutral ? Math.Round(Math.Clamp((blue - red) / neutralLevel * 2, -0.35, 0.35), 2) : 0,
            Tint = haveNeutral ? Math.Round(Math.Clamp((green - (red + blue) / 2.0) / neutralLevel * 3, -0.30, 0.30), 2) : 0,
        };
    }

    public static PixelImage Apply(PixelImage image, Enhancement e, NormRect? crop = null)
    {
        if (crop is { IsFull: false } area)
            image = Crop(image, area);
        if (e.IsIdentity)
            return image;
        var px = (byte[])image.Bgra.Clone();
        int w = image.Width, h = image.Height;

        if (e.RemoveDust)
            RemoveDust(px, w, h, image.Dpi);

        // Per-channel lookup tables: everything up to white balance is a curve per channel.
        var lut = new byte[3][];
        for (var c = 0; c < 3; c++)
        {
            lut[c] = new byte[256];
            for (var v = 0; v < 256; v++) lut[c][v] = (byte)v;
        }
        if (e.AutoColor || e.AutoContrast)
            ApplyLevels(px, lut, e.AutoColor);
        ApplyTone(lut, e);
        ApplyWhiteBalance(lut, e.Temperature, e.Tint);
        Parallel.For(0, h, y =>
        {
            for (int i = y * w * 4, end = i + w * 4; i < end; i += 4)
            {
                px[i] = lut[0][px[i]];
                px[i + 1] = lut[1][px[i + 1]];
                px[i + 2] = lut[2][px[i + 2]];
            }
        });

        if (Math.Abs(e.Saturation) > 0.001)
            Saturate(px, w, h, 1 + e.Saturation);
        if (e.Sharpness > 0.001)
            Sharpen(px, w, h, e.Sharpness, image.Dpi);
        return image with { Bgra = px };
    }

    private static PixelImage Crop(PixelImage image, NormRect area)
    {
        var left = Math.Clamp((int)Math.Round(area.X1 * image.Width), 0, image.Width - 1);
        var top = Math.Clamp((int)Math.Round(area.Y1 * image.Height), 0, image.Height - 1);
        var right = Math.Clamp((int)Math.Round(area.X2 * image.Width), left + 1, image.Width);
        var bottom = Math.Clamp((int)Math.Round(area.Y2 * image.Height), top + 1, image.Height);
        var width = right - left;
        var height = bottom - top;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            Buffer.BlockCopy(image.Bgra, ((top + y) * image.Width + left) * 4, pixels, y * width * 4, width * 4);
        return new PixelImage(pixels, width, height, image.Dpi);
    }

    // ---- Levels: auto colour / auto contrast ----

    /// <summary>
    /// Black and white points from the histogram (0.3% clipped at each end). Auto colour does it per channel, which also
    /// neutralises the colour cast of an aged print; auto contrast uses one range for all channels (colours untouched).
    /// </summary>
    private static void ApplyLevels(byte[] px, byte[][] lut, bool perChannel)
    {
        var hist = new long[3][];
        for (var c = 0; c < 3; c++) hist[c] = new long[256];
        // Every 4th pixel is plenty for statistics.
        for (var i = 0; i < px.Length; i += 16)
        {
            hist[0][px[i]]++; hist[1][px[i + 1]]++; hist[2][px[i + 2]]++;
        }
        var total = hist[0].Sum();
        (int Lo, int Hi) Range(long[] hst)
        {
            long acc = 0;
            int lo = 0, hi = 255;
            for (var v = 0; v < 256; v++) { acc += hst[v]; if (acc > total * 0.003) { lo = v; break; } }
            acc = 0;
            for (var v = 255; v >= 0; v--) { acc += hst[v]; if (acc > total * 0.003) { hi = v; break; } }
            return hi - lo < 32 ? (0, 255) : (lo, hi); // an almost flat photo: leave it
        }

        var ranges = Enumerable.Range(0, 3).Select(c => Range(hist[c])).ToArray();
        if (!perChannel)
        {
            var common = (Lo: ranges.Min(r => r.Lo), Hi: ranges.Max(r => r.Hi));
            ranges = [common, common, common];
        }
        for (var c = 0; c < 3; c++)
        {
            var (lo, hi) = ranges[c];
            for (var v = 0; v < 256; v++)
                lut[c][v] = Clamp((lut[c][v] - lo) * 255.0 / (hi - lo));
        }

        if (perChannel)
        {
            // Grey world on the mid-tones: whatever cast is left after stretching is pulled half-way to neutral.
            var mean = new double[3];
            for (var c = 0; c < 3; c++)
            {
                double sum = 0;
                for (var v = 0; v < 256; v++) sum += hist[c][v] * lut[c][v];
                mean[c] = sum / total;
            }
            var grey = mean.Average();
            for (var c = 0; c < 3; c++)
            {
                var gamma = Math.Clamp(Math.Log(grey / 255) / Math.Log(Math.Max(1, mean[c]) / 255), 0.7, 1.4);
                gamma = 1 + (gamma - 1) * 0.5;
                for (var v = 0; v < 256; v++)
                    lut[c][v] = Clamp(255 * Math.Pow(lut[c][v] / 255.0, gamma));
            }
        }
    }

    // ---- Tone curve ----

    private static void ApplyTone(byte[][] lut, Enhancement e)
    {
        if (e.Exposure == 0 && e.Contrast == 0 && e.Highlights == 0 && e.Shadows == 0)
            return;
        var curve = new double[256];
        for (var v = 0; v < 256; v++)
        {
            var x = v / 255.0;
            x *= Math.Pow(2, e.Exposure);                                     // ±1 stop
            x = 0.5 + (x - 0.5) * (1 + e.Contrast * 0.6);                    // around the middle
            var t = Math.Clamp(x, 0, 1);
            x += e.Shadows * 2 * t * (1 - t) * (1 - t);      // acts on the dark third, strongest around 1/3
            x += e.Highlights * 2 * t * t * (1 - t);         // acts on the bright third, strongest around 2/3
            curve[v] = Math.Clamp(x, 0, 1) * 255;
        }
        for (var c = 0; c < 3; c++)
        {
            for (var v = 0; v < 256; v++)
                lut[c][v] = Clamp(curve[lut[c][v]]);
        }
    }

    private static void ApplyWhiteBalance(byte[][] lut, double temperature, double tint)
    {
        if (temperature == 0 && tint == 0)
            return;
        // Warmer: more red, less blue; tint: green ↔ magenta.
        double r = 1 + temperature * 0.15 + tint * 0.05, g = 1 - tint * 0.1, b = 1 - temperature * 0.15 + tint * 0.05;
        for (var v = 0; v < 256; v++)
        {
            lut[0][v] = Clamp(lut[0][v] * b);
            lut[1][v] = Clamp(lut[1][v] * g);
            lut[2][v] = Clamp(lut[2][v] * r);
        }
    }

    private static void Saturate(byte[] px, int w, int h, double factor)
    {
        Parallel.For(0, h, y =>
        {
            for (int i = y * w * 4, end = i + w * 4; i < end; i += 4)
            {
                var l = (px[i] * 29 + px[i + 1] * 150 + px[i + 2] * 77) / 256.0;
                px[i] = Clamp(l + (px[i] - l) * factor);
                px[i + 1] = Clamp(l + (px[i + 1] - l) * factor);
                px[i + 2] = Clamp(l + (px[i + 2] - l) * factor);
            }
        });
    }

    // ---- Dust ----

    /// <summary>
    /// Specks of dust (light) and scratches in the emulsion (dark) are small spots that differ sharply from their
    /// surroundings. Pixels far from the local average are marked; marked spots larger than a speck are left alone
    /// (they are details: eyes, buttons, stars); the rest are filled with the median of the unmarked neighbours.
    /// </summary>
    private static void RemoveDust(byte[] px, int w, int h, int dpi)
    {
        var luma = new int[w * h];
        for (var i = 0; i < w * h; i++)
            luma[i] = (px[i * 4] * 29 + px[i * 4 + 1] * 150 + px[i * 4 + 2] * 77) >> 8;

        var r = Math.Max(2, dpi / 100);                  // neighbourhood ≈ 0.5 mm
        var mean = BoxMean(luma, w, h, r * 2);
        // How busy the surroundings are: on a patterned carpet or foliage every pixel stands out, dust does not.
        var deviation = new int[w * h];
        for (var i = 0; i < w * h; i++)
            deviation[i] = Math.Abs(luma[i] - mean[i]);
        var busyness = BoxMean(deviation, w, h, r * 4);
        var mask = new bool[w * h];
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                mask[i] = deviation[i] > 40 && deviation[i] > busyness[i] * 4;
            }
        });

        // Keep only small, compact spots (up to ~0.6 mm across): a thin line (a glasses frame, a hair) is a detail.
        var maxArea = Math.Max(6, (int)Math.Pow(dpi * 0.024, 2));
        var maxSide = Math.Max(3, (int)(dpi * 0.024));
        var seen = new bool[w * h];
        var spot = new List<int>();
        var stack = new Stack<int>();
        for (var start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || seen[start])
                continue;
            spot.Clear();
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                spot.Add(i);
                int x = i % w, y = i / w;
                if (x > 0 && mask[i - 1] && !seen[i - 1]) { seen[i - 1] = true; stack.Push(i - 1); }
                if (x < w - 1 && mask[i + 1] && !seen[i + 1]) { seen[i + 1] = true; stack.Push(i + 1); }
                if (y > 0 && mask[i - w] && !seen[i - w]) { seen[i - w] = true; stack.Push(i - w); }
                if (y < h - 1 && mask[i + w] && !seen[i + w]) { seen[i + w] = true; stack.Push(i + w); }
            }
            int minX = int.MaxValue, maxX = 0, minY = int.MaxValue, maxY = 0;
            foreach (var i in spot)
            {
                minX = Math.Min(minX, i % w); maxX = Math.Max(maxX, i % w);
                minY = Math.Min(minY, i / w); maxY = Math.Max(maxY, i / w);
            }
            int sw = maxX - minX + 1, sh = maxY - minY + 1;
            var compact = Math.Max(sw, sh) <= 2 * Math.Min(sw, sh) + 1;
            if (spot.Count > maxArea || Math.Max(sw, sh) > maxSide || !compact || !Isolated(minX, minY, maxX, maxY))
            {
                foreach (var i in spot) mask[i] = false;
            }
        }

        // Dust sits alone on a calm background; a piece of a line (a glasses frame, an edge) continues right next to it.
        bool Isolated(int x0, int y0, int x1, int y1)
        {
            var peak = 0;
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                    peak = Math.Max(peak, deviation[y * w + x]);
            const int ring = 3;
            int strong = 0, total = 0;
            for (var y = Math.Max(0, y0 - ring); y <= Math.Min(h - 1, y1 + ring); y++)
            {
                for (var x = Math.Max(0, x0 - ring); x <= Math.Min(w - 1, x1 + ring); x++)
                {
                    if (x >= x0 - 1 && x <= x1 + 1 && y >= y0 - 1 && y <= y1 + 1)
                        continue; // the spot and its own halo
                    total++;
                    if (deviation[y * w + x] > peak / 2)
                        strong++;
                }
            }
            return strong <= total / 12;
        }

        // Fill each marked pixel (and a 1-px rim, which carries the speck's halo) from the unmarked neighbourhood.
        var fill = (bool[])mask.Clone();
        for (var i = 0; i < mask.Length; i++)
        {
            if (!mask[i]) continue;
            int x = i % w, y = i / w;
            if (x > 0) fill[i - 1] = true;
            if (x < w - 1) fill[i + 1] = true;
            if (y > 0) fill[i - w] = true;
            if (y < h - 1) fill[i + w] = true;
        }
        var source = (byte[])px.Clone();
        var rr = r + 1;
        Parallel.For(0, h, y =>
        {
            var values = new byte[(2 * rr + 1) * (2 * rr + 1)];
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!fill[i]) continue;
                for (var c = 0; c < 3; c++)
                {
                    var n = 0;
                    for (var dy = -rr; dy <= rr && n < values.Length; dy++)
                    {
                        var yy = y + dy;
                        if (yy < 0 || yy >= h) continue;
                        for (var dx = -rr; dx <= rr && n < values.Length; dx++)
                        {
                            var xx = x + dx;
                            if (xx < 0 || xx >= w || fill[yy * w + xx]) continue;
                            values[n++] = source[(yy * w + xx) * 4 + c];
                        }
                    }
                    if (n > 0)
                    {
                        Array.Sort(values, 0, n);
                        px[i * 4 + c] = values[n / 2];
                    }
                }
            }
        });
    }

    /// <summary>Mean over a (2r+1)² square via an integral image.</summary>
    private static int[] BoxMean(int[] src, int w, int h, int r)
    {
        var sum = new long[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
        {
            long row = 0;
            for (var x = 0; x < w; x++)
            {
                row += src[y * w + x];
                sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + row;
            }
        }
        var dst = new int[w * h];
        Parallel.For(0, h, y =>
        {
            int y0 = Math.Max(0, y - r), y1 = Math.Min(h, y + r + 1);
            for (var x = 0; x < w; x++)
            {
                int x0 = Math.Max(0, x - r), x1 = Math.Min(w, x + r + 1);
                var s = sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0];
                dst[y * w + x] = (int)(s / ((y1 - y0) * (x1 - x0)));
            }
        });
        return dst;
    }

    // ---- Sharpening ----

    /// <summary>Unsharp mask on luminance only (no colour fringes), radius scaled to the resolution.</summary>
    private static void Sharpen(byte[] px, int w, int h, double amount, int dpi)
    {
        var luma = new int[w * h];
        for (var i = 0; i < w * h; i++)
            luma[i] = (px[i * 4] * 29 + px[i * 4 + 1] * 150 + px[i * 4 + 2] * 77) >> 8;
        var r = Math.Max(1, dpi / 300);
        // Three box blurs ≈ a Gaussian.
        var blur = BoxMean(BoxMean(BoxMean(luma, w, h, r), w, h, r), w, h, r);
        var k = amount * 1.2;
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var d = (luma[i] - blur[i]) * k;
                if (Math.Abs(d) < 2) continue; // leave flat areas (grain) alone
                px[i * 4] = Clamp(px[i * 4] + d);
                px[i * 4 + 1] = Clamp(px[i * 4 + 1] + d);
                px[i * 4 + 2] = Clamp(px[i * 4 + 2] + d);
            }
        });
    }

    private static byte Clamp(double v) => (byte)Math.Clamp((int)Math.Round(v), 0, 255);
}
