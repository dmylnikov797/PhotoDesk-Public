using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace PhotoDesk.Core.Immich;

public sealed class ImmichApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// How the app authenticates: a session token from password login (required for sync)
/// or, for older setups, an API key.
/// </summary>
public sealed record ImmichCredentials(string? AccessToken, string? ApiKey)
{
    public bool IsEmpty => string.IsNullOrEmpty(AccessToken) && string.IsNullOrEmpty(ApiKey);
    public override string ToString() => "Immich credentials [redacted]";
    public bool CanSync => !string.IsNullOrEmpty(AccessToken);
}

/// <summary>One line of the /sync/stream JSON-lines response.</summary>
public sealed record SyncLine(string Type, JsonElement Data, string Ack);

/// <summary>Thin typed wrapper over the Immich REST API.</summary>
public sealed class ImmichClient : IDisposable
{
    private const string UserAgent = "PhotoDesk/1.0 (Windows NT 10.0; Win64; x64)";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    // Same connection pool, no timeout: the first sync streams the whole library.
    private readonly HttpClient _streamHttp;

    public ImmichClient(string serverUrl, ImmichCredentials credentials)
    {
        ApiUrl = NormalizeApiUrl(serverUrl);
        Credentials = credentials;
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = 8,
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All,
        };
        _http = CreateHttp(handler, TimeSpan.FromSeconds(60));
        _streamHttp = CreateHttp(handler, Timeout.InfiniteTimeSpan);
    }

    private HttpClient CreateHttp(HttpMessageHandler handler, TimeSpan timeout)
    {
        var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = new Uri(ApiUrl + "/"), Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        if (!string.IsNullOrEmpty(Credentials.AccessToken))
            http.DefaultRequestHeaders.Authorization = new("Bearer", Credentials.AccessToken);
        else if (!string.IsNullOrEmpty(Credentials.ApiKey))
            http.DefaultRequestHeaders.Add("x-api-key", Credentials.ApiKey);
        return http;
    }

    public string ApiUrl { get; }

    public ImmichCredentials Credentials { get; }

    /// <summary>Password login; the returned access token identifies a new session ("device") on the server.</summary>
    public static async Task<LoginResponseDto> LoginAsync(string serverUrl, string email, string password, CancellationToken ct)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(NormalizeApiUrl(serverUrl) + "/"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        using var resp = await http.PostAsJsonAsync("auth/login", new { email, password }, Json, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        return (await resp.Content.ReadFromJsonAsync<LoginResponseDto>(Json, ct).ConfigureAwait(false))!;
    }

    public Task LogoutAsync(CancellationToken ct) => SendAsync(HttpMethod.Post, "auth/logout", new { }, ct);

    /// <summary>True when an Immich server answers at this address (its public "ping").</summary>
    public static async Task<bool> PingAsync(string serverUrl, CancellationToken ct)
    {
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(NormalizeApiUrl(serverUrl) + "/"), Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            var ping = await http.GetFromJsonAsync<ServerPingDto>("server/ping", Json, ct).ConfigureAwait(false);
            return ping is not null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or System.Text.Json.JsonException or NotSupportedException)
        {
            return false;
        }
    }

    // ---- Sync (session token only) ----

    public async IAsyncEnumerable<SyncLine> StreamSyncAsync(
        IReadOnlyCollection<string> types, bool reset, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "sync/stream")
        {
            Content = JsonContent.Create(new { types, reset }, options: Json),
        };
        using var resp = await _streamHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);

        using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false));
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0)
                continue;
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            yield return new SyncLine(
                root.GetProperty("type").GetString() ?? "",
                root.TryGetProperty("data", out var data) ? data.Clone() : default,
                root.TryGetProperty("ack", out var ack) ? ack.GetString() ?? "" : "");
        }
    }

    public Task AckSyncAsync(IReadOnlyCollection<string> acks, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, "sync/ack", new { acks }, ct);

    public static bool ValidAddresses(string local, string external)
    {
        try
        {
            if (local.Length > 0) NormalizeApiUrl(local);
            return external.Length == 0 || NormalizeApiUrl(external).StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }
        catch (UriFormatException) { return false; }
    }

    public static string NormalizeApiUrl(string url)
    {
        url = url.Trim().TrimEnd('/');
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("https" or "http")
            || u.UserInfo.Length != 0 || u.Query.Length != 0 || u.Fragment.Length != 0 || url.Contains('\\'))
            throw new UriFormatException(PhotoDesk.Core.Lang.Pick("Укажите адрес сервера без данных для входа, параметров и фрагмента.", "Enter a server URL without credentials, a query or a fragment."));
        if (u.Scheme == "http" && !IsLocal(u))
            throw new UriFormatException(PhotoDesk.Core.Lang.Pick("Для удалённых серверов используйте HTTPS.", "Use HTTPS for remote servers."));
        var root = u.AbsoluteUri.TrimEnd('/');
        return root.EndsWith("/api", StringComparison.OrdinalIgnoreCase) ? root : root + "/api";
    }

    private static bool IsLocal(Uri uri)
    {
        if (uri.IsLoopback) return true;
        if (!IPAddress.TryParse(uri.IdnHost, out var ip))
            return uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) || !uri.Host.Contains('.');
        var b = ip.GetAddressBytes();
        return b.Length == 4 ? b[0] == 10 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31
                             : (b[0] & 0xfe) == 0xfc || ip.IsIPv6LinkLocal;
    }

    public async Task<bool> PingAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var ping = await _http.GetFromJsonAsync<ServerPingDto>("server/ping", Json, cts.Token).ConfigureAwait(false);
            return ping?.Res == "pong";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    public Task<UserDto> GetMeAsync(CancellationToken ct) => GetJsonAsync<UserDto>("users/me", ct);

    public Task<ServerVersionDto> GetVersionAsync(CancellationToken ct) => GetJsonAsync<ServerVersionDto>("server/version", ct);


    public Task<List<TimeBucketDto>> GetTimeBucketsAsync(TimelineQuery query, CancellationToken ct) =>
        GetJsonAsync<List<TimeBucketDto>>("timeline/buckets" + query.ToQueryString(), ct);

    public Task<TimeBucketAssetsDto> GetTimeBucketAsync(string timeBucket, TimelineQuery query, CancellationToken ct) =>
        GetJsonAsync<TimeBucketAssetsDto>(
            "timeline/bucket" + query.ToQueryString() + "&timeBucket=" + Uri.EscapeDataString(timeBucket), ct);

    public Task<List<AlbumDto>> GetAlbumsAsync(CancellationToken ct) => GetJsonAsync<List<AlbumDto>>("albums", ct);

    public Task<List<MemoryDto>> GetOnThisDayAsync(DateOnly day, CancellationToken ct) =>
        GetJsonAsync<List<MemoryDto>>($"memories?type=on_this_day&for={day:yyyy-MM-dd}", ct);

    public async Task<List<PersonDto>> GetAllPeopleAsync(CancellationToken ct)
    {
        var result = new List<PersonDto>();
        for (var page = 1; ; page++)
        {
            var dto = await GetJsonAsync<PeoplePageDto>($"people?page={page}&size=1000&withHidden=false", ct).ConfigureAwait(false);
            result.AddRange(dto.People);
            if (!dto.HasNextPage || dto.People.Count == 0)
                return result;
        }
    }

    /// <summary>"Smart" (CLIP) search by meaning, narrowed by the metadata criteria of <paramref name="f"/>; most relevant first.</summary>
    public async Task<List<AssetDto>> SmartSearchAsync(Library.SearchFilter f, int size, CancellationToken ct)
    {
        var body = new Dictionary<string, object> { ["query"] = f.Text ?? "", ["size"] = size, ["page"] = 1, ["visibility"] = "timeline" };
        if (f.PersonIds.Count > 0) body["personIds"] = f.PersonIds;
        if (f.From is { } from) body["takenAfter"] = from.ToString("yyyy-MM-dd'T'00:00:00.000'Z'");
        if (f.To is { } to) body["takenBefore"] = to.AddDays(1).ToString("yyyy-MM-dd'T'00:00:00.000'Z'");
        if (f.Country is not null) body["country"] = f.Country;
        if (f.City is not null) body["city"] = f.City;
        if (f.Make is not null) body["make"] = f.Make;
        if (f.Model is not null) body["model"] = f.Model;
        if (f.IsVideo is { } video) body["type"] = video ? "VIDEO" : "IMAGE";
        if (f.FavoritesOnly) body["isFavorite"] = true;
        if (f.MinRating is { } rating) body["rating"] = rating;
        if (f.RejectedOnly) body["rating"] = -1;
        if (f.NotInAlbum) body["isNotInAlbum"] = true;
        if (f.AlbumId is not null) body["albumIds"] = new[] { f.AlbumId };

        using var resp = await SendRawAsync(HttpMethod.Post, "search/smart", body, ct).ConfigureAwait(false);
        var result = await resp.Content.ReadFromJsonAsync<SearchResponseDto>(Json, ct).ConfigureAwait(false);
        return result?.Assets.Items ?? [];
    }

    public Task<AssetDetailDto> GetAssetAsync(string id, CancellationToken ct) => GetJsonAsync<AssetDetailDto>($"assets/{id}", ct);

    // ---- Changes ----

    /// <summary>
    /// Bulk favorite / visibility change. PUT /assets is marked deprecated in 3.3.1 but has no replacement yet.
    /// </summary>
    public Task UpdateAssetsAsync(IReadOnlyCollection<string> ids, bool? isFavorite = null, string? visibility = null, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object> { ["ids"] = ids };
        if (isFavorite is not null) body["isFavorite"] = isFavorite.Value;
        if (visibility is not null) body["visibility"] = visibility;
        return SendAsync(HttpMethod.Put, "assets", body, ct);
    }

    /// <summary>Sets the photo's description (caption).</summary>
    public Task SetDescriptionAsync(string assetId, string description, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"assets/{assetId}", new { description }, ct);

    /// <summary>Comments on one photo within an album.</summary>
    public Task<List<ActivityDto>> GetCommentsAsync(string albumId, string assetId, CancellationToken ct) =>
        GetJsonAsync<List<ActivityDto>>($"activities?albumId={albumId}&assetId={assetId}&type=comment", ct);

    public async Task AddCommentAsync(string albumId, string assetId, string comment, CancellationToken ct)
    {
        using var _ = await PostJsonAsync("activities", new { albumId, assetId, type = "comment", comment }, ct).ConfigureAwait(false);
    }

    /// <summary>Sets or clears a person's birth date (PUT /people/{id}).</summary>
    public Task SetPersonBirthDateAsync(string personId, DateOnly? date, CancellationToken ct) =>
        SendAsync(HttpMethod.Put, $"people/{personId}",
            new Dictionary<string, object?> { ["birthDate"] = date?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }, ct);

    // ---- Non-destructive edits (crop / rotate / mirror); the original file stays untouched ----

    public async Task<List<(string Action, JsonElement Parameters)>> GetEditsAsync(string id, CancellationToken ct = default)
    {
        using var resp = await _http.GetAsync($"assets/{id}/edits", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("edits", out var edits)
            ? edits.EnumerateArray().Select(e => (e.GetProperty("action").GetString() ?? "", e.GetProperty("parameters").Clone())).ToList()
            : [];
    }

    /// <summary>Replaces the asset's whole edit list.</summary>
    public Task SetEditsAsync(string id, IReadOnlyList<object> edits, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"assets/{id}/edits", new { edits }, ct);

    public async Task RemoveEditsAsync(string id, CancellationToken ct = default)
    {
        using var resp = await _http.DeleteAsync($"assets/{id}/edits", ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
    }

    /// <summary>Rating 1–5 (stars), -1 (rejected) or null (unrated). Immich 3 no longer accepts 0.</summary>
    public Task SetRatingAsync(IReadOnlyCollection<string> ids, int? rating, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, "assets", new Dictionary<string, object?> { ["ids"] = ids, ["rating"] = rating }, ct);

    /// <summary>Moves assets to the trash (no force: they can be restored).</summary>
    public Task TrashAssetsAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, "assets", new { ids, force = false }, ct);

    public Task RestoreFromTrashAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, "trash/restore/assets", new { ids }, ct);

    public Task AddToAlbumAsync(string albumId, IReadOnlyCollection<string> ids, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, $"albums/{albumId}/assets", new { ids }, ct);

    public Task RemoveFromAlbumAsync(string albumId, IReadOnlyCollection<string> ids, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Delete, $"albums/{albumId}/assets", new { ids }, ct);

    public Task SetAlbumCoverAsync(string albumId, string assetId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Patch, $"albums/{albumId}", new { albumThumbnailAssetId = assetId }, ct);

    /// <summary>A public link to these photos (Immich's shared link); returns its key, the last part of ".../share/&lt;key&gt;".</summary>
    public async Task<string> CreateSharedLinkAsync(IReadOnlyCollection<string> assetIds, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Post, "shared-links",
            new { type = "INDIVIDUAL", assetIds, allowDownload = true, showMetadata = true }, ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        return doc.RootElement.GetProperty("key").GetString() ?? throw new InvalidOperationException(PhotoDesk.Core.Lang.Pick("Сервер не вернул ключ ссылки.", "No link key in the server's answer."));
    }

    public async Task<AlbumDto> CreateAlbumAsync(string name, IReadOnlyCollection<string> assetIds, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Post, "albums", new { albumName = name, assetIds }, ct).ConfigureAwait(false);
        return (await resp.Content.ReadFromJsonAsync<AlbumDto>(Json, ct).ConfigureAwait(false))!;
    }

    public async Task<byte[]> GetMediaAsync(string id, MediaKind kind, CancellationToken ct)
    {
        var path = kind switch
        {
            // edited=true: show crops/rotations made in Immich (the default returns the unedited image).
            MediaKind.Thumbnail => $"assets/{id}/thumbnail?size=thumbnail&edited=true",
            MediaKind.Preview => $"assets/{id}/thumbnail?size=preview&edited=true",
            MediaKind.PreviewUnedited => $"assets/{id}/thumbnail?size=preview&edited=false",
            MediaKind.PersonFace => $"people/{id}/thumbnail",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        using var resp = await _http.GetAsync(path, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private async Task<T> GetJsonAsync<T>(string path, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(path, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        return (await resp.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false))!;
    }


    internal async Task<JsonDocument> PostJsonAsync(string path, object body, CancellationToken ct)
    {
        using var resp = await SendRawAsync(HttpMethod.Post, path, body, ct).ConfigureAwait(false);
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    internal Task PostAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Post, path, body, ct);

    internal async Task<JsonDocument> GetJsonDocumentAsync(string path, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(path, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Response with headers read only (no timeout): the caller streams the body.</summary>
    internal async Task<HttpResponseMessage> GetStreamingAsync(string path, CancellationToken ct)
    {
        var resp = await _streamHttp.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            await EnsureSuccessAsync(resp).ConfigureAwait(false);
            return resp;
        }
        catch
        {
            resp.Dispose();
            throw;
        }
    }

    internal async Task<JsonDocument> PostMultipartAsync(string path, MultipartFormDataContent form, CancellationToken ct)
    {
        using var resp = await _streamHttp.PostAsync(path, form, ct).ConfigureAwait(false);
        await EnsureSuccessAsync(resp).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    internal Task PutJsonAsync(string path, object body, CancellationToken ct) => SendAsync(HttpMethod.Put, path, body, ct);

    /// <summary>A video (Immich's playback version), or a byte range of it; the body is read as it arrives.</summary>
    public async Task<HttpResponseMessage> GetVideoAsync(string id, string? range, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"assets/{id}/video/playback");
        if (!string.IsNullOrEmpty(range))
            request.Headers.TryAddWithoutValidation("Range", range);
        var resp = await _streamHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            await EnsureSuccessAsync(resp).ConfigureAwait(false);
            return resp;
        }
        catch
        {
            resp.Dispose();
            throw;
        }
    }

    internal async Task SendAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        using var _ = await SendRawAsync(method, path, body, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: Json) };
        var resp = await _http.SendAsync(request, ct).ConfigureAwait(false);
        try
        {
            await EnsureSuccessAsync(resp).ConfigureAwait(false);
            return resp;
        }
        catch
        {
            resp.Dispose();
            throw;
        }
    }

    private static Task EnsureSuccessAsync(HttpResponseMessage resp)
    {
        if (!resp.IsSuccessStatusCode)
            throw new ImmichApiException(resp.StatusCode, $"Immich HTTP {(int)resp.StatusCode}");
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _http.Dispose();
        _streamHttp.Dispose();
    }
}
