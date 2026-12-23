namespace PhotoDesk.Core.Immich;

/// <summary>A face found on a photo; the box is in pixels of an image of <see cref="ImageWidth"/> × <see cref="ImageHeight"/>.</summary>
public sealed record FaceBox(string? PersonId, int X1, int Y1, int X2, int Y2, int ImageWidth, int ImageHeight);

public static class ImmichFacesApi
{
    /// <summary>All faces Immich found on a photo, with the person each belongs to.</summary>
    public static async Task<List<FaceBox>> GetFacesAsync(this ImmichClient client, string assetId, CancellationToken ct)
    {
        using var doc = await client.GetJsonDocumentAsync($"faces?id={assetId}", ct).ConfigureAwait(false);
        var result = new List<FaceBox>();
        foreach (var f in doc.RootElement.EnumerateArray())
        {
            string? personId = f.TryGetProperty("person", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Object
                ? p.GetProperty("id").GetString() : null;
            result.Add(new FaceBox(personId,
                f.GetProperty("boundingBoxX1").GetInt32(), f.GetProperty("boundingBoxY1").GetInt32(),
                f.GetProperty("boundingBoxX2").GetInt32(), f.GetProperty("boundingBoxY2").GetInt32(),
                f.GetProperty("imageWidth").GetInt32(), f.GetProperty("imageHeight").GetInt32()));
        }
        return result;
    }

    /// <summary>Name and birth date of a person (null birth date clears it).</summary>
    public static Task UpdatePersonAsync(this ImmichClient client, string personId, string name, DateOnly? birthDate, CancellationToken ct) =>
        client.SendAsync(HttpMethod.Put, $"people/{personId}", new Dictionary<string, object?>
        {
            ["name"] = name,
            ["birthDate"] = birthDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        }, ct);

}
