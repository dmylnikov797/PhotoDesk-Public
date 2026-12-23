using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Settings;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>
/// Hosts the OpenStreetMap view in WebView2.
/// </summary>
public static class MapHost
{
    private const string AppHost = "desktop.invalid";
    private const string CacheHost = "thumbs.invalid";

    public static string NotLoadedText => PhotoDesk.Core.Lang.Pick("Не удалось открыть локальную карту.", "Unable to open the local map.");
    public static string ErrorText(JsonElement message) => NotLoadedText;

    /// <summary>
    /// Prepares the WebView2 and opens the map; returns an error text when WebView2 is unavailable.
    /// </summary>
    public static async Task<string?> InitAsync(WebView2 view, Action<JsonElement> onMessage)
    {
        if (view.CoreWebView2 is { } ready)
        {
            Open(ready);
            return null;
        }
        try
        {
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(
                "", Path.Combine(SettingsStore.DataDir, "WebView2"), new CoreWebView2EnvironmentOptions());
            await view.EnsureCoreWebView2Async(env);
        }
        catch (Exception ex)
        {
            return T("Для карты нужен компонент Microsoft Edge WebView2. ") + ex.Message;
        }

        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += (_, e) => e.Cancel = e.Uri != $"https://{AppHost}/map.html?lang={PhotoDesk.Core.Lang.Code}";
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.SetVirtualHostNameToFolderMapping(AppHost, Path.Combine(AppContext.BaseDirectory, "Assets"), CoreWebView2HostResourceAccessKind.Deny);
        // Thumbnails are handed over by the app itself (not a folder mapping, which in a long-running window could stop
        // serving files): from the disk cache, or downloaded first when a photo has none yet.
        core.AddWebResourceRequestedFilter($"https://{CacheHost}/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) => ServeThumbnail(core, args);
        // The web view takes the mouse for itself: its side buttons are passed to the window's back / forward.
        await core.AddScriptToExecuteOnDocumentCreatedAsync("""
            window.addEventListener('mouseup', e => {
                if (e.button !== 3 && e.button !== 4) return;
                e.preventDefault();
                window.chrome.webview.postMessage({ type: e.button === 3 ? 'nav-back' : 'nav-forward' });
            }, true);
            """);
        core.WebMessageReceived += (_, args) =>
        {
            if (args.Source != $"https://{AppHost}/map.html?lang={PhotoDesk.Core.Lang.Code}") return;
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var type = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "nav-back")
                App.Window?.GoBack();
            else if (type == "nav-forward")
                App.Window?.GoForward();
            else
                onMessage(doc.RootElement.Clone());
        };
        Open(core);
        return null;
    }

    private static async void ServeThumbnail(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs args)
    {
        // https://thumbs.invalid/thumbs/ab/<asset id>
        var id = Path.GetFileName(new Uri(args.Request.Uri).AbsolutePath);
        if (!AssetId.IsMatch(id))
        {
            args.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var deferral = args.GetDeferral();
        try
        {
            var bytes = await AppServices.Media.GetAsync(id, MediaKind.Thumbnail);
            args.Response = bytes is { Length: > 0 }
                ? core.Environment.CreateWebResourceResponse(new MemoryStream(bytes).AsRandomAccessStream(), 200, "OK",
                    $"Content-Type: {ImageType(bytes)}\nCache-Control: no-store")
                : core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        }
        catch (Exception)
        {
            args.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private static readonly Regex AssetId = new("^[0-9a-fA-F-]{8,64}$", RegexOptions.Compiled);

    private static string ImageType(byte[] b) =>
        b.Length > 12 && b[0] == (byte)'R' && b[8] == (byte)'W' ? "image/webp"
        : b.Length > 3 && b[0] == 0x89 && b[1] == (byte)'P' ? "image/png"
        : "image/jpeg";

    private static void Open(CoreWebView2 core) => core.Navigate($"https://{AppHost}/map.html?lang={PhotoDesk.Core.Lang.Code}");

    /// <summary>Sends all photos with coordinates to the map; returns how many were sent.</summary>
    public static async Task<int> SendPointsAsync(WebView2 view)
    {
        var points = await AppServices.Library.GetMapPointsAsync();
        var payload = JsonSerializer.Serialize(new
        {
            type = "points",
            points = points.Select(p => new object[] { p.Id, Math.Round(p.Lat, 6), Math.Round(p.Lon, 6) }),
        });
        view.CoreWebView2?.PostWebMessageAsJson(payload);
        return points.Count;
    }
}
