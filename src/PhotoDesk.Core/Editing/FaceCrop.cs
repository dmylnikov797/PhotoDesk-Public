using PhotoDesk.Core.Immich;

namespace PhotoDesk.Core.Editing;

public static class FaceCrop
{
    /// <summary>Maps detected faces into the current preview, accounting for Immich's crop and rotation.</summary>
    public static IReadOnlyList<NormRect> VisibleFaces(IEnumerable<FaceBox> faces, EditState edits)
    {
        var viewport = edits.Crop ?? NormRect.Full;
        var visible = new List<NormRect>();
        foreach (var face in faces)
        {
            if (face.ImageWidth <= 0 || face.ImageHeight <= 0 || face.X2 <= face.X1 || face.Y2 <= face.Y1)
                continue;

            var relative = new NormRect(
                (face.X1 / (double)face.ImageWidth - viewport.X1) / viewport.Width,
                (face.Y1 / (double)face.ImageHeight - viewport.Y1) / viewport.Height,
                (face.X2 / (double)face.ImageWidth - viewport.X1) / viewport.Width,
                (face.Y2 / (double)face.ImageHeight - viewport.Y1) / viewport.Height).Normalized();
            if (relative.Width > 0 && relative.Height > 0)
                visible.Add(EditMath.ToRotated(relative, edits.Angle));
        }
        return visible;
    }

    /// <summary>Finds the largest crop at the requested aspect that contains every visible face.</summary>
    public static NormRect? Suggest(IReadOnlyList<NormRect> faces, double imageAspect, double targetAspect)
    {
        if (faces.Count == 0)
            return null;

        var bounds = new NormRect(faces.Min(f => f.X1), faces.Min(f => f.Y1), faces.Max(f => f.X2), faces.Max(f => f.Y2));
        var width = Math.Min(1, targetAspect / imageAspect);
        var height = Math.Min(1, imageAspect / targetAspect);
        var left = Math.Max(0, bounds.X2 - width);
        var right = Math.Min(1 - width, bounds.X1);
        var top = Math.Max(0, bounds.Y2 - height);
        var bottom = Math.Min(1 - height, bounds.Y1);
        if (left > right || top > bottom)
            return null;

        // Center the group horizontally and leave a little extra space below faces for shoulders.
        var x = Math.Clamp((bounds.X1 + bounds.X2 - width) / 2, left, right);
        var y = Math.Clamp((bounds.Y1 + bounds.Y2) / 2 - height * 0.42, top, bottom);
        return new NormRect(x, y, x + width, y + height);
    }
}
