using System.Net;
using PhotoDesk.Core.Settings;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Core.Immich;

public enum ConnectionRoute
{
    None,
    Local,
    External,
}

/// <summary>Picks the LAN address when reachable and falls back to the internet address.</summary>
public sealed class ConnectionManager
{
    public ImmichClient? Client { get; private set; }
    public ConnectionRoute Route { get; private set; }
    public UserDto? User { get; private set; }
    public ServerVersionDto? ServerVersion { get; private set; }

    public event EventHandler? Changed;

    /// <returns>null on success, otherwise a user-facing error message.</returns>
    public async Task<string?> ConnectAsync(AppSettings settings, ImmichCredentials credentials, CancellationToken ct = default)
    {
        if (credentials.IsEmpty)
            return T("Войдите в аккаунт Immich.");

        Disconnect();
        if (!ImmichClient.ValidAddresses(settings.LocalUrl, settings.ExternalUrl))
            return PhotoDesk.Core.Lang.Pick("Проверьте адреса серверов. Для удалённых подключений используйте HTTPS.", "Check server addresses. Use HTTPS for remote connections.");
        var errors = new List<string>();
        var candidates = new[]
        {
            (Url: settings.LocalUrl, Route: ConnectionRoute.Local, Timeout: TimeSpan.FromSeconds(2)),
            (Url: settings.ExternalUrl, Route: ConnectionRoute.External, Timeout: TimeSpan.FromSeconds(8)),
        };

        foreach (var (url, route, timeout) in candidates)
        {
            if (string.IsNullOrWhiteSpace(url))
                continue;

            var client = new ImmichClient(url, credentials);
            if (!await client.PingAsync(timeout, ct).ConfigureAwait(false))
            {
                errors.Add(F("{0} — сервер не отвечает", client.ApiUrl));
                client.Dispose();
                continue;
            }

            try
            {
                User = await client.GetMeAsync(ct).ConfigureAwait(false);
                ServerVersion = await client.GetVersionAsync(ct).ConfigureAwait(false);
            }
            catch (ImmichApiException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                client.Dispose();
                return credentials.CanSync
                    ? T("Сессия истекла или была отозвана в Immich. Войдите снова.")
                    : T("Сервер отвечает, но API-ключ не подходит или у него нет нужных прав.");
            }

            Client = client;
            Route = route;
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return errors.Count == 0 ? T("Не указан адрес сервера.") : string.Join(Environment.NewLine, errors);
    }

    /// <summary>Demo mode: looks connected on the local network, but there is no client, so nothing goes to a server.</summary>
    public void UseDemo()
    {
        Disconnect();
        User = Demo.DemoMode.User;
        ServerVersion = Demo.DemoMode.ServerVersion;
        Route = ConnectionRoute.Local;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Disconnect()
    {
        Client?.Dispose();
        Client = null;
        Route = ConnectionRoute.None;
        User = null;
        ServerVersion = null;
    }
}
