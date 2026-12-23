using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Android.Webkit;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using PhotoDesk.Core.Immich;
using PhotoDesk.Mobile.Services;
using AWebView = Android.Webkit.WebView;
using WebView = Microsoft.Maui.Controls.WebView;

namespace PhotoDesk.Mobile;

/// <summary>Local map. Photo identifiers stay inside the app and its Immich connection.</summary>
public sealed class MapView : WebView
{
    public const string Origin = "https://mobile.invalid";

    public event Action<string, string>? Message;

    internal void Raise(string kind, string value) => MainThread.BeginInvokeOnMainThread(() => Message?.Invoke(kind, value));

    /// <summary>The photos inside the visible part of the map.</summary>
    public async Task<List<string>> AreaIdsAsync()
    {
        var ids = await EvaluateJavaScriptAsync("areaIds()") ?? "";
        return ids.Trim('"').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }
}

public sealed partial class MapViewHandler : WebViewHandler
{
    protected override void ConnectHandler(AWebView platformView)
    {
        base.ConnectHandler(platformView);
        platformView.Settings.JavaScriptEnabled = true;
        platformView.Settings.AllowFileAccess = false;
        platformView.Settings.AllowContentAccess = false;
        var client = new Client(this);
        platformView.Post(() =>
        {
            platformView.SetWebViewClient(client);
            platformView.LoadUrl(MapView.Origin + "/map.html?lang=" + Core.Lang.Code);
        });
    }

    private sealed partial class Client(MapViewHandler handler) : MauiWebViewClient(handler)
    {
        [GeneratedRegex("^[0-9a-fA-F-]{8,64}$")]
        private static partial Regex AssetId();

        public override bool ShouldOverrideUrlLoading(AWebView? view, IWebResourceRequest? request) =>
            request?.Url?.ToString() != MapView.Origin + "/map.html?lang=" + Core.Lang.Code;

        public override WebResourceResponse? ShouldInterceptRequest(AWebView? view, IWebResourceRequest? request)
        {
            if (request?.Url is { Scheme: "https", Host: "tile.openstreetmap.org" } && !request.IsForMainFrame)
                return null;
            if (request?.Url is not { Scheme: "https", Host: "mobile.invalid" } url)
                return new WebResourceResponse("text/plain", "utf-8", new MemoryStream());
            var path = url.Path ?? "";
            try
            {
                if (path is "/map.html" or "/photos.js" or "/world.js" or "/leaflet.js" or "/leaflet.markercluster.js" or "/leaflet.css" or "/markercluster.css")
                {
                    var type = path.EndsWith(".js") ? "application/javascript" : path.EndsWith(".css") ? "text/css" : "text/html";
                    return Respond(type, FileSystem.OpenAppPackageFileAsync(path[1..]).GetAwaiter().GetResult());
                }
                if (path == "/points.json")
                {
                    var points = Phone.Db?.GetMapPoints() ?? [];
                    var json = JsonSerializer.Serialize(points.Select(p => new object[] { p.Id, Math.Round(p.Lat, 5), Math.Round(p.Lon, 5) }));
                    return Respond("application/json", new MemoryStream(Encoding.UTF8.GetBytes(json)));
                }
                if (path.StartsWith("/thumbs/", StringComparison.Ordinal) && path[8..] is var id && AssetId().IsMatch(id))
                {
                    // Called off the UI thread: waiting for the download here is fine.
                    if (Phone.Media.GetFileAsync(id, MediaKind.Thumbnail).GetAwaiter().GetResult() is { } file)
                    {
                        var bytes = File.ReadAllBytes(file);
                        return Respond(ImageType(bytes), new MemoryStream(bytes), "no-store");
                    }
                }
                else if (path.StartsWith("/msg/", StringComparison.Ordinal))
                {
                    var parts = path[5..].Split('/', 2);
                    (handler.VirtualView as MapView)?.Raise(parts[0], parts.Length > 1 ? parts[1] : "");
                    return Respond("text/plain", new MemoryStream());
                }
            }
            catch (Exception)
            {
                // A thumbnail that could not be fetched: the pin stays grey.
            }
            return new WebResourceResponse("text/plain", "utf-8", 404, "Not Found", new Dictionary<string, string>(), new MemoryStream());
        }

        private static WebResourceResponse Respond(string type, Stream data, string? cache = null) =>
            new(type, "utf-8", 200, "OK", new Dictionary<string, string> { ["Cache-Control"] = cache ?? "no-store" }, data);

        private static string ImageType(byte[] b) =>
            b.Length > 12 && b[0] == (byte)'R' && b[8] == (byte)'W' ? "image/webp"
            : b.Length > 3 && b[0] == 0x89 && b[1] == (byte)'P' ? "image/png"
            : "image/jpeg";
    }
}
