using System.Globalization;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core.Immich;
using PhotoDesk.Core.Settings;
using PhotoDesk.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

public sealed partial class SettingsPage : Page
{
    private static readonly CultureInfo RuCulture = PhotoDesk.Core.Lang.Culture;

    private bool _filling;

    public SettingsPage()
    {
        InitializeComponent();
        AppServices.Library.StatusChanged += () => { if (IsLoaded) _ = RefreshCacheInfoAsync(); };
        VersionText.Text = $"PhotoDesk {typeof(App).Assembly.GetName().Version?.ToString(3)}" + (Core.Demo.DemoMode.IsOn ? T(" · демо-режим") : "");
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        FillFields();
        _ = RefreshCacheInfoAsync();
    }

    private void FillFields()
    {
        _filling = true;
        var s = AppServices.Settings.Current;
        LocalUrlBox.Text = s.LocalUrl;
        ExternalUrlBox.Text = s.ExternalUrl;
        LanguageChoice.SelectedIndex = s.Language == "ru" ? 1 : 0;
        ThemeChoice.SelectedIndex = s.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        EmailBox.Text = s.Email;
        PrefetchToggle.IsOn = s.PrefetchThumbnails;
        PreviewLimitBox.Value = Math.Round(s.PreviewCacheLimitMb / 1024.0, 1);

        var credentials = AppServices.Settings.GetCredentials();
        var user = AppServices.Connection.User;
        var signedIn = credentials.CanSync;
        SignedInPanel.Visibility = Ui.Visible(signedIn);
        SignInPanel.Visibility = Ui.Collapsed(signedIn);
        LegacyBar.IsOpen = !signedIn && !string.IsNullOrEmpty(credentials.ApiKey);
        AccountName.Text = user?.Name ?? s.Email;
        AccountEmail.Text = user is null ? T("Нет связи с сервером") : user.Email;
        AccountPicture.DisplayName = user?.Name ?? s.Email;
        _filling = false;
    }

    // ---- Account ----

    private void PasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            SignIn_Click(sender, e);
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        var local = LocalUrlBox.Text.Trim();
        var external = ExternalUrlBox.Text.Trim();
        var email = EmailBox.Text.Trim();
        SignInButton.IsEnabled = false;
        Busy.IsActive = true;
        try
        {
            var (name, error) = await SignIn.RunAsync(local, external, email, PasswordBox.Password);
            PasswordBox.Password = "";
            if (error is not null)
            {
                Show(InfoBarSeverity.Error, error);
                return;
            }
            Show(InfoBarSeverity.Success, F("Вы вошли как {0}. Начинается синхронизация библиотеки — прогресс виден вверху окна.", name));
            FillFields();
        }
        finally
        {
            SignInButton.IsEnabled = true;
            Busy.IsActive = false;
        }
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Выйти из аккаунта?"),
            Content = T("Сессия PhotoDesk будет закрыта на сервере. Офлайн-библиотека останется на диске и снова станет доступна после входа."),
            PrimaryButtonText = T("Выйти"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        if (AppServices.Connection.Client is { } client)
        {
            try { await client.LogoutAsync(CancellationToken.None); }
            catch (Exception) { /* the token is dropped locally anyway */ }
        }
        var store = AppServices.Settings;
        AppServices.Upload.Stop();
        store.SetAccessToken(null);
        store.Current.ProtectedApiKey = null;
        store.Current.Email = store.Current.LocalUrl = store.Current.ExternalUrl = "";
        LocalUrlBox.Text = ExternalUrlBox.Text = EmailBox.Text = PasswordBox.Password = "";
        store.Current.LastUserId = null;
        store.Save();
        AppServices.Library.CloseUser();
        AppServices.Connection.Disconnect();
        App.Window!.ShowWelcome();
    }

    // ---- Appearance ----

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || LanguageChoice.SelectedIndex < 0) return;
        var store = AppServices.Settings;
        store.Current.Language = LanguageChoice.SelectedIndex == 1 ? "ru" : "en";
        store.Save();
        RestartHint.Visibility = store.Current.Language == Core.Lang.Code ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ThemeChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling)
            return;
        var theme = ThemeChoice.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
        AppServices.Settings.Current.Theme = theme;
        AppServices.Settings.Save();
        App.Window!.ApplyTheme(theme);
    }

    // ---- About ----

    private async void Report_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = await Task.Run(ProblemReport.Create);
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        }
        catch (Exception ex)
        {
            Show(InfoBarSeverity.Error, T("Не удалось собрать отчёт: ") + ex.Message);
        }
    }

    private void Show(InfoBarSeverity severity, string message)
    {
        ResultBar.Severity = severity;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }

    // ---- Cache & sync ----

    private async Task RefreshCacheInfoAsync()
    {
        var library = AppServices.Library;
        var db = library.Db;
        var (dbSize, thumbs, previews, lastSync) = await Task.Run(() =>
        {
            long dbBytes = 0;
            string? last = null;
            if (db is not null)
            {
                foreach (var suffix in new[] { "", "-wal" })
                {
                    var f = new FileInfo(db.Path + suffix);
                    if (f.Exists) dbBytes += f.Length;
                }
                last = db.GetKv("last_sync");
            }
            return (dbBytes, AppServices.Media.GetSize(MediaKind.Thumbnail), AppServices.Media.GetSize(MediaKind.Preview), last);
        });

        SyncInfo.Text = library.Activity switch
        {
            LibraryActivity.Syncing => F("Идёт синхронизация… обработано {0:N0} записей.", library.SyncedRecords),
            _ when !library.HasData => T("Библиотека ещё не синхронизирована."),
            _ when DateTime.TryParse(lastSync, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) =>
                F("Последняя синхронизация: {0}.", t.ToLocalTime().ToString("d MMMM, HH:mm", RuCulture)),
            _ => "",
        };
        if (library.Activity == LibraryActivity.Idle && library.LastError is { } error)
            SyncInfo.Text += F(" Ошибка последней попытки: {0}", error);
        CacheInfo.Text = F("База библиотеки: {0} · Миниатюры: {1} · Превью: {2}", Mb(dbSize), Mb(thumbs), Mb(previews))
            + (library.PrefetchTotal > 0 ? F(" · Миниатюр загружено {0:N0} из {1:N0}", library.PrefetchDone, library.PrefetchTotal) : "");
        SyncButton.IsEnabled = library.Activity != LibraryActivity.Syncing && AppServices.Settings.GetCredentials().CanSync;
    }

    private static string Mb(long bytes) => bytes >= 1024L * 1024 * 1024
        ? F("{0:0.##} ГБ", bytes / 1024d / 1024 / 1024)
        : F("{0:0} МБ", bytes / 1024d / 1024);

    private void PrefetchToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_filling)
            return;
        AppServices.Settings.Current.PrefetchThumbnails = PrefetchToggle.IsOn;
        AppServices.Settings.Save();
        if (PrefetchToggle.IsOn)
            AppServices.Library.StartPrefetch();
        else
            AppServices.Library.CloseUser();
    }

    private async void PreviewLimitBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_filling || double.IsNaN(args.NewValue))
            return;
        AppServices.Settings.Current.PreviewCacheLimitMb = (int)(args.NewValue * 1024);
        AppServices.Settings.Save();
        await AppServices.Library.EnforcePreviewLimitAsync();
        await RefreshCacheInfoAsync();
    }

    private async void SyncNow_Click(object sender, RoutedEventArgs e)
    {
        await AppServices.Library.SyncNowAsync();
        await RefreshCacheInfoAsync();
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = T("Очистить кэш изображений?"),
            Content = T("Миниатюры и превью будут удалены с диска и загрузятся заново при просмотре. Библиотека (даты, альбомы, люди) останется."),
            PrimaryButtonText = T("Очистить"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        AppServices.Library.CloseUser();
        await Task.Run(AppServices.Media.Clear);
        await RefreshCacheInfoAsync();
        AppServices.Library.StartPrefetch();
    }
}
