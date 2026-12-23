using System.Text.Json;

namespace PhotoDesk.Core.Editing;

/// <summary>Rectangle in normalized coordinates (0..1) of an image.</summary>
public readonly record struct NormRect(double X1, double Y1, double X2, double Y2)
{
    public static NormRect Full { get; } = new(0, 0, 1, 1);

    public double Width => X2 - X1;
    public double Height => Y2 - Y1;

    /// <summary>Practically the whole image (so no crop is needed).</summary>
    public bool IsFull => X1 <= 0.002 && Y1 <= 0.002 && X2 >= 0.998 && Y2 >= 0.998;

    public NormRect Normalized() => new(
        Math.Clamp(Math.Min(X1, X2), 0, 1), Math.Clamp(Math.Min(Y1, Y2), 0, 1),
        Math.Clamp(Math.Max(X1, X2), 0, 1), Math.Clamp(Math.Max(Y1, Y2), 0, 1));
}

/// <summary>
/// Non-destructive Immich edits in PhotoDesk's normalized form: an optional crop of the original
/// (in its own coordinates) followed by a clockwise rotation. Immich applies the edit list in order.
/// </summary>
public sealed record EditState(int Angle, NormRect? Crop, bool HasUnsupported)
{
    public static EditState None { get; } = new(0, null, false);

    public bool IsEmpty => Angle == 0 && Crop is null;

    public EditState Rotate(int delta) => this with { Angle = EditMath.NormalizeAngle(Angle + delta) };

    /// <summary>
    /// Reads the server's edit list. Crops that come after a rotation (as the Immich web editor may store them)
    /// are converted back to original coordinates; mirrors are not supported and only flagged.
    /// </summary>
    /// <param name="width">Width of the original (oriented) image in pixels.</param>
    /// <param name="height">Height of the original (oriented) image in pixels.</param>
    public static EditState Parse(IEnumerable<(string Action, JsonElement Parameters)> edits, int width, int height)
    {
        var angle = 0;
        NormRect? crop = null;
        var unsupported = false;
        foreach (var (action, p) in edits)
        {
            switch (action)
            {
                case "rotate":
                    angle = EditMath.NormalizeAngle(angle + p.GetProperty("angle").GetInt32());
                    break;
                case "crop":
                    // Coordinates are in pixels of the image as it looks after the preceding edits.
                    var (w, h) = angle is 90 or 270 ? (height, width) : (width, height);
                    var cropOrigin = crop ?? NormRect.Full;
                    var x = p.GetProperty("x").GetDouble() / w;
                    var y = p.GetProperty("y").GetDouble() / h;
                    var inRotated = new NormRect(x, y, x + p.GetProperty("width").GetDouble() / w, y + p.GetProperty("height").GetDouble() / h);
                    var inOriginal = EditMath.FromRotated(inRotated, angle);
                    // Nested crops: map into the previous crop's coordinate space.
                    crop = new NormRect(
                        cropOrigin.X1 + inOriginal.X1 * cropOrigin.Width, cropOrigin.Y1 + inOriginal.Y1 * cropOrigin.Height,
                        cropOrigin.X1 + inOriginal.X2 * cropOrigin.Width, cropOrigin.Y1 + inOriginal.Y2 * cropOrigin.Height).Normalized();
                    break;
                default:
                    unsupported = true;
                    break;
            }
        }
        return new EditState(angle, crop is { IsFull: true } ? null : crop, unsupported);
    }

    /// <summary>The edit list to send: crop (original pixels) first, then rotate.</summary>
    public List<object> ToEdits(int width, int height)
    {
        var list = new List<object>();
        if (Crop is { } c && !c.IsFull)
        {
            var x = (int)Math.Round(c.X1 * width);
            var y = (int)Math.Round(c.Y1 * height);
            list.Add(new
            {
                action = "crop",
                parameters = new
                {
                    x, y,
                    width = Math.Max(1, Math.Min(width - x, (int)Math.Round(c.Width * width))),
                    height = Math.Max(1, Math.Min(height - y, (int)Math.Round(c.Height * height))),
                },
            });
        }
        if (Angle != 0)
            list.Add(new { action = "rotate", parameters = new { angle = Angle } });
        return list;
    }
}

public static class EditMath
{
    public static int NormalizeAngle(int angle) => ((angle % 360) + 360) % 360 / 90 * 90;

    /// <summary>Maps a rectangle from original coordinates to the image rotated clockwise by <paramref name="angle"/>.</summary>
    public static NormRect ToRotated(NormRect r, int angle)
    {
        var (ax, ay) = Point(r.X1, r.Y1, angle);
        var (bx, by) = Point(r.X2, r.Y2, angle);
        return new NormRect(ax, ay, bx, by).Normalized();
    }

    /// <summary>Inverse of <see cref="ToRotated"/>.</summary>
    public static NormRect FromRotated(NormRect r, int angle) => ToRotated(r, NormalizeAngle(360 - angle));

    // Clockwise rotation of a normalized point.
    private static (double X, double Y) Point(double x, double y, int angle) => NormalizeAngle(angle) switch
    {
        90 => (1 - y, x),
        180 => (1 - x, 1 - y),
        270 => (y, 1 - x),
        _ => (x, y),
    };
}
