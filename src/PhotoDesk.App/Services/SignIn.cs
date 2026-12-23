using System.Net;
using PhotoDesk.Core.Immich;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Services;

/// <summary>Password login shared by the welcome page and Settings: tries the LAN address first, then the internet one.</summary>
public static class SignIn
{
    /// <returns>The user's name on success, otherwise a user-facing error in <c>Error</c>.</returns>
    public static async Task<(string? Name, string? Error)> RunAsync(string local, string external, string email, string password)
    {
        if (local.Length == 0 && external.Length == 0)
            return (null, T("Укажите хотя бы один адрес сервера."));
        if (email.Length == 0 || password.Length == 0)
            return (null, T("Укажите email и пароль."));

        if (!ImmichClient.ValidAddresses(local, external))
            return (null, PhotoDesk.Core.Lang.Pick("Проверьте адреса серверов. Для удалённых подключений используйте HTTPS.", "Check server addresses. Use HTTPS for remote connections."));
        LoginResponseDto? login = null;
        string? error = null;
        foreach (var url in new[] { local, external }.Where(u => u.Length > 0))
        {
            try
            {
                login = await ImmichClient.LoginAsync(url, email, password, CancellationToken.None);
                break;
            }
            catch (ImmichApiException ex) when (ex.Status is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            {
                error = T("Неверный email или пароль.");
                break;
            }
            catch (Exception ex) when (LibraryService.IsNetworkError(ex))
            {
                error = F("Сервер {0} не отвечает.", url);
            }
        }
        if (login is null)
            return (null, error ?? T("Не удалось войти."));

        var store = AppServices.Settings;
        store.Current.LocalUrl = local;
        store.Current.ExternalUrl = external;
        store.Current.Email = email;
        store.SetAccessToken(login.AccessToken);
        store.Current.ProtectedApiKey = null; // the session replaces the old API key
        store.Current.LastUserId = login.UserId;
        store.Save();

        var connectError = await App.Window!.ConnectAsync();
        if (connectError is not null)
            return (null, connectError);
        _ = AppServices.Library.SyncNowAsync();
        return (login.Name, null);
    }
}
