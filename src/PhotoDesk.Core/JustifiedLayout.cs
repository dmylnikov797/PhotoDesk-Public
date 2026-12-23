namespace PhotoDesk.Core;

public readonly record struct JustifiedRow(int Start, int Count, double Height);

/// <summary>
/// Packs photos into rows that fill the available width while keeping each photo's aspect ratio
/// (the "justified" layout used by Immich and Google Photos).
/// </summary>
public static class JustifiedLayout
{
    // Extreme panoramas or slivers would otherwise produce unusable tiles.
    public const double MinRatio = 0.5;
    public const double MaxRatio = 3.0;

    public static double ClampRatio(double? ratio) =>
        ratio is double r && r > 0 && double.IsFinite(r) ? Math.Clamp(r, MinRatio, MaxRatio) : 1.0;

    /// <param name="ratios">Width / height of each photo, already clamped.</param>
    /// <param name="width">Row width available for photos.</param>
    /// <param name="targetHeight">Preferred row height; actual rows are scaled to fill the width.</param>
    /// <param name="spacing">Gap between photos in a row.</param>
    public static List<JustifiedRow> Compute(IReadOnlyList<double> ratios, double width, double targetHeight, double spacing)
    {
        var rows = new List<JustifiedRow>();
        if (width <= 0 || ratios.Count == 0)
            return rows;

        var start = 0;
        var sum = 0.0;
        for (var i = 0; i < ratios.Count; i++)
        {
            sum += ratios[i];
            var count = i - start + 1;
            var rowWidthAtTarget = sum * targetHeight + (count - 1) * spacing;
            if (rowWidthAtTarget >= width)
            {
                var height = (width - (count - 1) * spacing) / sum;
                rows.Add(new JustifiedRow(start, count, height));
                start = i + 1;
                sum = 0;
            }
        }

        // The last, incomplete row keeps the target height instead of being stretched.
        if (start < ratios.Count)
            rows.Add(new JustifiedRow(start, ratios.Count - start, targetHeight));
        return rows;
    }
}
