using System.Security.Cryptography;
using Microsoft.UI.Dispatching;
using PhotoDesk.Core.Editing;
using PhotoDesk.Core.Immich;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// Rotate / crop through Immich's non-destructive edits: the original file stays untouched and every
/// Immich client shows the edited version. Needs the server (edits are applied there).
/// </summary>
public static class EditService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1.5);
    private const int PollAttempts = 10;

    /// <summary>Raised on the UI thread once fresh thumbnails/previews of an edited asset are in the cache.</summary>
    public static event Action<string>? AssetEdited;

    /// <summary>Demo mode shows the tools but keeps no edits (there is no server to apply them).</summary>
    public static bool IsAvailable => AppServices.Connection.Client is not null || Core.Demo.DemoMode.IsOn;

    public static async Task<(EditState State, int Width, int Height)> GetStateAsync(string id, CancellationToken ct = default)
    {
        var (width, height) = await GetSizeAsync(id);
        if (Core.Demo.DemoMode.IsOn)
            return (EditState.Parse([], width, height), width, height);
        var edits = await RequireClient().GetEditsAsync(id, ct);
        return (EditState.Parse(edits, width, height), width, height);
    }

    /// <param name="degrees">+90 = clockwise (right), -90 = counter-clockwise (left).</param>
    public static async Task RotateAsync(string id, int degrees)
    {
        var (state, width, height) = await GetStateAsync(id);
        if (state.HasUnsupported)
            throw new InvalidOperationException(T("У фото есть правки из веб-интерфейса Immich (отражение), которые PhotoDesk не умеет менять."));
        await SaveAsync(id, state.Rotate(degrees), width, height);
    }

    /// <param name="crop">In original-image coordinates; null removes the crop.</param>
    public static async Task SetCropAsync(string id, EditState current, NormRect? crop, int width, int height) =>
        await SaveAsync(id, current with { Crop = crop is { IsFull: true } ? null : crop }, width, height);

    private static async Task SaveAsync(string id, EditState state, int width, int height)
    {
        if (Core.Demo.DemoMode.IsOn)
        {
            AssetEdited?.Invoke(id);
            return;
        }
        var client = RequireClient();
        var before = await ReadCachedHashAsync(id);
        if (state.IsEmpty)
            await client.RemoveEditsAsync(id);
        else
            await client.SetEditsAsync(id, state.ToEdits(width, height));

        AppServices.Media.Invalidate(id);
        _ = RefreshWhenReadyAsync(id, before, DispatcherQueue.GetForCurrentThread());
    }

    /// <summary>The server re-renders thumbnails in a background job; poll until the new ones are there.</summary>
    private static async Task RefreshWhenReadyAsync(string id, string? before, DispatcherQueue? ui)
    {
        for (var attempt = 0; attempt < PollAttempts; attempt++)
        {
            await Task.Delay(PollInterval);
            var preview = await AppServices.Media.RefreshAsync(id, MediaKind.Preview);
            if (preview is null)
                continue;
            if (before is null || Hash(preview) != before || attempt == PollAttempts - 1)
            {
                await AppServices.Media.RefreshAsync(id, MediaKind.Thumbnail);
                break;
            }
        }
        if (ui is null) AssetEdited?.Invoke(id);
        else ui.TryEnqueue(() => AssetEdited?.Invoke(id));
    }

    /// <summary>Pixel size of the original, as the edit coordinates refer to it.</summary>
    private static async Task<(int Width, int Height)> GetSizeAsync(string id)
    {
        var detail = await AppServices.Library.GetAssetDetailAsync(id)
                     ?? throw new InvalidOperationException(T("Не удалось получить сведения о фото."));
        if (detail.Width is > 0 && detail.Height is > 0)
            return (detail.Width.Value, detail.Height.Value);

        var exif = detail.ExifInfo;
        if (exif?.ExifImageWidth is > 0 && exif.ExifImageHeight is > 0)
        {
            // EXIF orientations 5–8 mean the stored image is turned by 90°.
            var swapped = exif.Orientation is "5" or "6" or "7" or "8";
            return swapped ? (exif.ExifImageHeight.Value, exif.ExifImageWidth.Value) : (exif.ExifImageWidth.Value, exif.ExifImageHeight.Value);
        }
        throw new InvalidOperationException(T("Неизвестен размер фото."));
    }

    private static ImmichClient RequireClient() =>
        AppServices.Connection.Client ?? throw new InvalidOperationException(T("Поворот и обрезка работают только при подключении к серверу."));

    private static async Task<string?> ReadCachedHashAsync(string id)
    {
        var bytes = await AppServices.Media.GetAsync(id, MediaKind.Preview);
        return bytes is null ? null : Hash(bytes);
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA1.HashData(bytes));
}
