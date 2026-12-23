using Android.Content;
using Android.Provider;
using AUri = Android.Net.Uri;

namespace PhotoDesk.Mobile;

/// <summary>A photo or video another app shared with PhotoDesk, copied into the app's cache.</summary>
public sealed record SharedFile(string Path, string Name, bool IsVideo, DateTime Taken);

/// <summary>
/// "Поделиться → PhotoDesk" from a gallery, a messenger or a file manager: the files are copied out of the sending app
/// (its permission to read them lasts only while our screen is open) and wait here until the tabs can show them.
/// </summary>
public static class ShareInbox
{
    private static readonly List<SharedFile> Pending = [];

    /// <summary>New files arrived (on the main thread).</summary>
    public static event Action? Arrived;

    /// <summary>Shared items that were not photos or videos (a document, say) and were left out.</summary>
    private static int _skipped;

    /// <summary>Photos the sending app didn't let us read.</summary>
    private static int _unreadable;

    /// <summary>Something to show: files, or only a note that what came was not photos.</summary>
    public static bool HasNews
    {
        get { lock (Pending) return Pending.Count > 0 || _skipped > 0 || _unreadable > 0; }
    }

    public static (List<SharedFile> Files, int Skipped, int Unreadable) TakeAll()
    {
        lock (Pending)
        {
            var result = (Pending.ToList(), _skipped, _unreadable);
            Pending.Clear();
            _skipped = _unreadable = 0;
            return result;
        }
    }

    /// <summary>Reads a SEND / SEND_MULTIPLE intent; anything else is ignored.</summary>
    public static void Take(Context context, Intent? intent)
    {
        if (intent?.Action is not (Intent.ActionSend or Intent.ActionSendMultiple))
            return;
        var uris = Uris(intent);
        // Handled once: a screen rotation must not bring the same files again.
        intent.SetAction(null);
        if (uris.Count == 0)
            return;
        var resolver = context.ContentResolver!;
        _ = Task.Run(() =>
        {
            var folder = System.IO.Path.Combine(FileSystem.CacheDirectory, "shared", DateTime.Now.Ticks.ToString());
            Directory.CreateDirectory(folder);
            var files = new List<SharedFile>();
            int skipped = 0, unreadable = 0;
            foreach (var uri in uris)
            {
                try
                {
                    var mime = resolver.GetType(uri) ?? "";
                    var (name, taken) = Describe(resolver, uri);
                    var isVideo = mime.StartsWith("video/", StringComparison.Ordinal) || IsVideoName(name);
                    if (!isVideo && !mime.StartsWith("image/", StringComparison.Ordinal) && !IsPhotoName(name))
                    {
                        skipped++;
                        continue;
                    }
                    var path = System.IO.Path.Combine(folder, $"{files.Count:D3}_{Safe(name)}");
                    using (var input = resolver.OpenInputStream(uri))
                    using (var output = File.Create(path))
                        input!.CopyTo(output);
                    files.Add(new SharedFile(path, name, isVideo, taken));
                }
                catch (Exception)
                {
                    unreadable++;
                }
            }
            MainThread.BeginInvokeOnMainThread(() =>
            {
                lock (Pending)
                {
                    Pending.AddRange(files);
                    _skipped += skipped;
                    _unreadable += unreadable;
                }
                Arrived?.Invoke();
            });
        });
    }

    private static List<AUri> Uris(Intent intent)
    {
        var uris = new List<AUri>();
        // Most apps put the files in ClipData too (that is also what carries the read permission).
        if (intent.ClipData is { } clip)
            for (var i = 0; i < clip.ItemCount; i++)
                if (clip.GetItemAt(i)?.Uri is { } uri)
                    uris.Add(uri);
        if (uris.Count > 0)
            return uris;
#pragma warning disable CA1422, CS0618 // The typed overloads exist only from Android 13.
        if (intent.Action == Intent.ActionSend && intent.GetParcelableExtra(Intent.ExtraStream) is AUri one)
            uris.Add(one);
        else if (intent.GetParcelableArrayListExtra(Intent.ExtraStream) is { } many)
            uris.AddRange(many.OfType<AUri>());
#pragma warning restore CA1422, CS0618
        return uris;
    }

    /// <summary>The file name and, when the sending app tells it, when the photo was taken.</summary>
    private static (string Name, DateTime Taken) Describe(ContentResolver resolver, AUri uri)
    {
        var name = uri.LastPathSegment ?? "photo";
        var taken = DateTime.Now;
        try
        {
            using var cursor = resolver.Query(uri, null, null, null, null);
            if (cursor is not null && cursor.MoveToFirst())
            {
                var nameColumn = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                if (nameColumn >= 0 && cursor.GetString(nameColumn) is { Length: > 0 } display)
                    name = display;
                // Galleries give the shot's date; messengers usually don't (Immich then takes it from the file itself).
                foreach (var column in new[] { MediaStore.IMediaColumns.DateTaken, "last_modified" })
                {
                    var index = cursor.GetColumnIndex(column);
                    if (index >= 0 && !cursor.IsNull(index) && cursor.GetLong(index) is > 0 and var ms)
                    {
                        taken = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
                        break;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Some apps refuse queries: the name from the address will do.
        }
        return (name, taken);
    }

    private static string Safe(string name) =>
        string.Concat(name.Select(c => System.IO.Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static bool IsVideoName(string name) =>
        new[] { ".mp4", ".mov", ".3gp", ".mkv", ".webm" }.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static bool IsPhotoName(string name) =>
        new[] { ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".dng" }.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
}
