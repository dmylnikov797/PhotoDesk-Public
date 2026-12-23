using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Upload;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Core.Demo;

/// <summary>
/// Demo mode (<c>PhotoDesk.exe --demo</c>) for presentations and the user guide: its own data folder with a made-up
/// library (made by tools/make-demo-data.py), a made-up user, no requests to any server. Uploads are
/// simulated so their progress and speed graphs can be shown. <c>--demo-page=NAME</c> opens a page right away.
/// </summary>
public static class DemoMode
{
    private static readonly string[] Args = Environment.GetCommandLineArgs();

    public static bool IsOn { get; } = Args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));

    public static string? StartPage { get; } = Args
        .Where(a => a.StartsWith("--demo-page=", StringComparison.OrdinalIgnoreCase))
        .Select(a => a["--demo-page=".Length..].ToLowerInvariant())
        .FirstOrDefault();

    public const string UserId = "d0e1a2b3-0000-4000-8000-000000000001";

    public static UserDto User { get; } = new() { Id = UserId, Name = "Demo User", Email = "demo@example.invalid" }; // i18n: keep (demo data)

    public static ServerVersionDto ServerVersion { get; } = new() { Major = 3, Minor = 3, Patch = 1 };

    /// <summary>A plausible, slightly noisy transfer speed in bytes per second.</summary>
    private static long Speed(Random rnd, double meanMb, ref double drift)
    {
        drift = Math.Clamp(drift + (rnd.NextDouble() - 0.5) * 0.35, -0.45, 0.45);
        var mb = meanMb * (1 + drift + (rnd.NextDouble() - 0.5) * 0.3);
        return (long)(Math.Max(0.5, mb) * 1024 * 1024);
    }

    /// <summary>
    /// Works through the demo upload queue (rows made by the demo data script): 2 files in parallel, ~11 MB/s,
    /// some files turn out to be already in Immich.
    /// </summary>
    public static async Task SimulateUploadAsync(UploadStore store, UploadProgress p, PauseGate pause, CancellationToken ct)
    {
        var rnd = new Random(11);
        var items = store.Get(UploadState.Pending, UploadState.Ready, UploadState.Uploading);
        if (items.Count == 0)
        {
            p.Phase = UploadPhase.Done;
            p.Message = T("Очередь пуста.");
            return;
        }

        p.Phase = UploadPhase.Preparing;
        p.ToPrepare = items.Count;
        p.Message = T("Считаем контрольные суммы и спрашиваем Immich, что у него уже есть…");
        foreach (var _ in items)
        {
            p.Hashed();
            await Task.Delay(15, ct);
        }

        var duplicates = items.Where((_, i) => i % 9 == 4).ToList();
        foreach (var d in duplicates)
        {
            store.SetState(d.Id, UploadState.Duplicate);
            p.Duplicate();
        }
        var queue = items.Except(duplicates).ToList();
        p.Phase = UploadPhase.Uploading;
        p.ToUpload = queue.Count;
        p.BytesToSend = queue.Sum(i => i.Size);
        p.Message = F("Загружаем новые: {0} файлов.", queue.Count);

        var drift = 0.0;
        foreach (var pair in queue.Chunk(2))
        {
            foreach (var item in pair) store.SetState(item.Id, UploadState.Uploading);
            p.CurrentFile = Path.GetFileName(pair[0].Path);
            var left = pair.Sum(i => i.Size);
            while (left > 0)
            {
                await pause.WaitAsync(ct);
                var chunk = Math.Min(left, Speed(rnd, 11, ref drift) / 5);
                p.AddBytes(chunk);
                left -= chunk;
                await Task.Delay(200, ct);
            }
            foreach (var item in pair)
            {
                store.SetState(item.Id, UploadState.Done, assetId: Guid.NewGuid().ToString());
                p.Uploaded();
            }
        }
        p.Phase = UploadPhase.Done;
        p.Message = T("Загрузка завершена.");
    }
}
