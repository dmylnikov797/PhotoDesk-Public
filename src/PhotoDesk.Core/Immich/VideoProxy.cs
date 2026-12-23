using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhotoDesk.Core.Immich;

/// <summary>
/// Lets the Windows media player stream videos from Immich. The player cannot add Immich's session header, so it
/// plays http://127.0.0.1:port/{secret}/{assetId} and this tiny server forwards each (range) request to
/// /assets/{id}/video/playback with the header, passing the bytes through as they arrive — seeking is instant and
/// nothing is downloaded in full. Only this computer can connect, and only with the random secret in the address.
/// </summary>
public sealed class VideoProxy : IDisposable
{
    private readonly Func<ImmichClient?> _client;
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly string _secret = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();

    public VideoProxy(Func<ImmichClient?> client)
    {
        _client = client;
        _listener.Start();
        _ = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The address the player should open for a video asset.</summary>
    public Uri UrlFor(string assetId) =>
        new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{_secret}/{assetId}");

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient connection;
            try
            {
                connection = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
            _ = Task.Run(() => ServeAsync(connection));
        }
    }

    private async Task ServeAsync(TcpClient connection)
    {
        using var _ = connection;
        var stream = connection.GetStream();
        try
        {
            var (method, path, range) = await ReadRequestAsync(stream).ConfigureAwait(false);
            var parts = path.Trim('/').Split('/');
            if (parts.Length != 2 || parts[0] != _secret || _client() is not { } client)
            {
                await WriteHeadAsync(stream, "404 Not Found", null, 0, null).ConfigureAwait(false);
                return;
            }
            using var response = await client.GetVideoAsync(parts[1], range, _stop.Token).ConfigureAwait(false);
            var partial = response.StatusCode == HttpStatusCode.PartialContent;
            var length = response.Content.Headers.ContentLength;
            var contentRange = response.Content.Headers.ContentRange?.ToString();
            var type = response.Content.Headers.ContentType?.ToString() ?? "video/mp4";
            await WriteHeadAsync(stream, partial ? "206 Partial Content" : "200 OK", type, length, contentRange).ConfigureAwait(false);
            if (method != "HEAD")
            {
                await using var body = await response.Content.ReadAsStreamAsync(_stop.Token).ConfigureAwait(false);
                await body.CopyToAsync(stream, 256 * 1024, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The player closes connections it no longer needs (after a seek): nothing to do.
        }
    }

    private static async Task<(string Method, string Path, string? Range)> ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var used = 0;
        while (used < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(used)).ConfigureAwait(false);
            if (n == 0)
                break;
            used += n;
            if (Encoding.ASCII.GetString(buffer, 0, used).Contains("\r\n\r\n"))
                break;
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, used).Split("\r\n");
        var first = lines[0].Split(' ');
        var range = lines.Skip(1)
            .FirstOrDefault(l => l.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))?[6..].Trim();
        return (first.ElementAtOrDefault(0) ?? "GET", first.ElementAtOrDefault(1) ?? "/", range);
    }

    private static async Task WriteHeadAsync(NetworkStream stream, string status, string? type, long? length, string? contentRange)
    {
        var head = new StringBuilder($"HTTP/1.1 {status}\r\nAccept-Ranges: bytes\r\nConnection: close\r\n");
        if (type is not null) head.Append($"Content-Type: {type}\r\n");
        if (length is not null) head.Append($"Content-Length: {length}\r\n");
        if (contentRange is not null) head.Append($"Content-Range: {contentRange}\r\n");
        head.Append("\r\n");
        var bytes = Encoding.ASCII.GetBytes(head.ToString());
        await stream.WriteAsync(bytes).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
