using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>
/// The settings, opened from the account badge in the header: the account and the server, uploading the phone's
/// photos, reminders, the app (language and the error log), signing out — a list in sections, each line a target.
/// </summary>
public sealed class SettingsPage : ContentPage
{
    private readonly Label _name = new Label { FontSize = TextSize.Title, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation }
        .Paint(Label.TextColorProperty, Theme.OnSurface);
    private readonly Label _email = new Label { FontSize = TextSize.Small, LineBreakMode = LineBreakMode.TailTruncation }
        .Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
    private readonly ContentView _avatar = new() { VerticalOptions = LayoutOptions.Center };
    private readonly ListRow _server = new("server", "");
    private readonly ListRow _sync = new("sync", T("Синхронизировать сейчас"));
    private readonly ListRow _backupNow = new("upload", T("Загрузить сейчас"));
    private readonly ListRow _log = new("log", T("Журнал ошибок"));

    public SettingsPage()
    {
        Title = T("Настройки");

        // ---- Account and server ----
        var account = new Grid
        {
            ColumnSpacing = Space.L,
            Padding = new Thickness(Space.XS, Space.S),
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
        };
        account.Add(_avatar);
        account.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _name, _email } }, 1);
        _sync.Clicked = SyncAsync;

        // ---- Uploading the camera's photos ----
        var backupToggle = Ui.Toggle(PhoneBackup.IsEnabled);
        var backup = new ListRow("upload", T("Загружать снимки с телефона"), T("Фото и видео с камеры сами уходят в Immich, в фоне."), backupToggle);
        var wifiOnly = new ListRow("wifi", T("Только по Wi-Fi"), trailing: Ui.Toggle(PhoneBackup.WifiOnly).Also(t => t.Toggled += (_, e) =>
        {
            Preferences.Set(PhoneBackup.WifiOnlyKey, e.Value);
            PhoneBackup.Schedule();
        }));
        var chargingOnly = new ListRow("battery", T("Только когда телефон заряжается"), trailing: Ui.Toggle(PhoneBackup.ChargingOnly).Also(t => t.Toggled += (_, e) =>
        {
            Preferences.Set(PhoneBackup.ChargingOnlyKey, e.Value);
            PhoneBackup.Schedule();
        }));
        void ShowBackupOptions(bool on) => wifiOnly.IsVisible = chargingOnly.IsVisible = _backupNow.IsVisible = on;
        ShowBackupOptions(PhoneBackup.IsEnabled);
        backupToggle.Toggled += async (_, e) =>
        {
            if (e.Value == PhoneBackup.IsEnabled)
                return;
            if (e.Value)
            {
                if (Phone.IsDemo)
                {
                    Snack.Show(T("В демо-режиме загрузка не работает."));
                    backupToggle.IsToggled = false;
                    return;
                }
                if (!await PhoneBackup.RequestAccessAsync())
                {
                    await DisplayAlertAsync(T("Загрузка с телефона"), T("Без доступа к фото загружать нечего. Разрешение можно дать в настройках Android → Приложения → PhotoDesk."), T("Понятно"));
                    backupToggle.IsToggled = false;
                    return;
                }
                var older = await DisplayAlertAsync(T("Загрузка с телефона"),
                    T("Загружать только новые снимки или и те, что уже есть на телефоне? То, что уже есть в Immich, повторно не отправится."),
                    T("И старые тоже"), T("Только новые"));
                PhoneBackup.SetEnabled(true, older);
            }
            else
                PhoneBackup.SetEnabled(false, false);
            ShowBackupOptions(e.Value);
            _backupNow.Detail = PhoneBackup.LastResult;
        };
        _backupNow.Clicked = BackupNowAsync;

        // ---- Reminders ----
        var remind = new ListRow("bell", T("Утром напоминать «В этот день»"), T("Около 9:00, если есть фото этого дня из прошлых лет."),
            Ui.Toggle(MemoriesNotifier.IsEnabled).Also(t => t.Toggled += async (_, e) =>
            {
                Preferences.Set(MemoriesNotifier.EnabledKey, e.Value);
                await App.ArmRemindersAsync();
            }));

        // ---- The app ----
        var languages = new[] { Core.Lang.System, Core.Lang.Russian, Core.Lang.English };
        var languageNames = new[] { T("Как в телефоне"), "Русский", "English" }; // i18n: keep
        var language = new ListRow("language", T("Язык"), languageNames[Math.Max(0, Array.IndexOf(languages, Preferences.Get(Phone.LanguageKey, Core.Lang.English)))]); // i18n: keep
        language.Clicked = async () =>
        {
            var choice = await DisplayActionSheetAsync(T("Язык"), T("Отмена"), null, languageNames); // i18n: keep
            var index = Array.IndexOf(languageNames, choice);
            if (index < 0 || languages[index] == Preferences.Get(Phone.LanguageKey, Core.Lang.English))
                return;
            Preferences.Set(Phone.LanguageKey, languages[index]);
            language.Detail = languageNames[index];
            await DisplayAlertAsync(T("Язык"), T("Перезапустите приложение, чтобы сменить язык."), "OK"); // i18n: keep
        };
        _log.Clicked = async () =>
        {
            var send = T("Отправить разработчику");
            var clear = T("Очистить");
            var choice = await DisplayActionSheetAsync(T("Журнал ошибок"), T("Отмена"), null, send, clear);
            if (choice == send)
                await CrashLog.ShareAsync();
            else if (choice == clear)
            {
                CrashLog.Clear();
                ShowCrashLog();
            }
        };

        var signOut = new ListRow("logout", T("Выйти из аккаунта")).Danger();
        signOut.Clicked = async () =>
        {
            if (!await DisplayAlertAsync(T("Выйти?"), T("Ключ сессии будет удалён с телефона. Фото на сервере не затрагиваются."), T("Выйти"), T("Отмена")))
                return;
            await Phone.SignOutAsync();
            if (Window is { } window)
                window.Page = new NavigationPage(new WelcomePage());
        };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(Space.L, Space.S, Space.L, Space.XL),
                Spacing = Space.XL,
                Children =
                {
                    account,
                    Ui.Section(T("Сервер"), _server, _sync),
                    Ui.Section(T("Загрузка с телефона"), backup, wifiOnly, chargingOnly, _backupNow),
                    Ui.Section(T("Уведомления"), remind),
                    Ui.Section(T("Приложение"), language, _log),
                    Ui.Section(T("Аккаунт"), signOut),
                    Ui.Text(F("PhotoDesk для Android {0}", AppInfo.Current.VersionString), TextSize.Caption, muted: true)
                        .Also(l => l.HorizontalTextAlignment = TextAlignment.Center),
                },
            },
        };
    }

    private async Task SyncAsync()
    {
        _sync.Detail = T("Синхронизация…");
        var error = await Phone.SyncAsync(new Progress<int>(n => _sync.Detail = F("Получено записей: {0:N0}…", n)));
        _sync.Detail = error ?? T("Библиотека обновлена.");
        ShowServer();
    }

    private async Task BackupNowAsync()
    {
        if (PhoneBackup.IsRunning)
            return;
        _backupNow.Detail = T("Ищем новые снимки…");
        try
        {
            var progress = new Progress<string>(s => _backupNow.Detail = s);
            var result = await Task.Run(() => PhoneBackup.RunAsync(progress, CancellationToken.None));
            // Progress reports arrive later than the result: show the result after them.
            await Task.Delay(100);
            _backupNow.Detail = result == T("В демо-режиме загрузка не работает.") || result == T("Загрузка уже идёт.") ? result : PhoneBackup.LastResult;
        }
        catch (Exception ex)
        {
            _backupNow.Detail = Ui.Problem(ex);
        }
    }

    private void ShowCrashLog()
    {
        var count = CrashLog.Count;
        _log.IsVisible = count > 0;
        _log.Detail = F("Записей: {0} — пришлите журнал разработчику, чтобы ошибку исправили.", count);
    }

    private void ShowServer()
    {
        var c = Phone.Connection;
        _server.Title = Phone.IsDemo ? T("Демо-режим")
            : c.Client is null ? T("Нет связи с сервером")
            : F("Immich {0}.{1}.{2} · ", c.ServerVersion?.Major, c.ServerVersion?.Minor, c.ServerVersion?.Patch) +
              (c.Route == Core.Immich.ConnectionRoute.Local ? T("домашняя сеть") : T("через интернет"));
        _server.Detail = Phone.IsDemo ? T("Выдуманная библиотека, без сервера.")
            : c.Client is null ? T("Показана библиотека, сохранённая на телефоне.")
            : c.Route == Core.Immich.ConnectionRoute.Local ? Phone.Settings.LocalUrl : Phone.Settings.ExternalUrl;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        var user = Phone.Connection.User;
        var name = Phone.IsDemo ? Core.Demo.DemoMode.User.Name : user?.Name is { Length: > 0 } n ? n : Phone.Settings.Email;
        _name.Text = name;
        _email.Text = Phone.IsDemo ? T("Демо-режим") : user?.Email ?? Phone.Settings.Email;
        _avatar.Content = Ui.Avatar(name, 56);
        ShowServer();
        if (string.IsNullOrEmpty(_sync.Detail))
            _sync.Detail = Phone.LastSyncError ?? (Phone.Db?.HasData == true ? T("Библиотека сохранена на телефоне.") : T("Библиотека ещё не загружена."));
        if (!PhoneBackup.IsRunning)
            _backupNow.Detail = PhoneBackup.LastResult;
        ShowCrashLog();
    }
}
