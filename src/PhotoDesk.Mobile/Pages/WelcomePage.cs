using PhotoDesk.Mobile.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>First start: the Immich server's addresses (at home and from the internet), email and password.</summary>
public sealed class WelcomePage : ContentPage
{
    private readonly Entry _local = new() { Placeholder = "https://server.example:2283", Keyboard = Keyboard.Url };
    private readonly Entry _external = new() { Placeholder = "https://photos.example.com", Keyboard = Keyboard.Url };
    private readonly Entry _email = new() { Placeholder = "email", Keyboard = Keyboard.Email };
    private readonly Entry _password = new() { Placeholder = T("пароль"), IsPassword = true };
    private readonly Label _error = new() { TextColor = Colors.IndianRed, IsVisible = false };
    private readonly ActivityIndicator _busy = Ui.Wheel();
    private readonly Button _signIn = Ui.Primary(T("Войти"));

    public WelcomePage()
    {
        _local.Text = Phone.Settings.LocalUrl;
        _external.Text = Phone.Settings.ExternalUrl;
        _email.Text = Phone.Settings.Email;
        _signIn.Clicked += async (_, _) => await SignInAsync();
        _password.Completed += async (_, _) => await SignInAsync();
        var show = Ui.Check(false);
        show.CheckedChanged += (_, e) => _password.IsPassword = !e.Value;
        var showRow = new HorizontalStackLayout { Children = { show, Ui.Text(T("Показать пароль"), TextSize.Small).Also(l => l.VerticalOptions = LayoutOptions.Center) } };

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = new Thickness(24, 48, 24, 24),
                Spacing = 14,
                Children =
                {
                    new Image { Source = "logo.png", HeightRequest = 72, WidthRequest = 72, HorizontalOptions = LayoutOptions.Start },
                    Ui.Title("PhotoDesk"),
                    Ui.Text(T("Ваши фото из Immich даже без интернета, дни рождения и «В этот день»."), 15, muted: true),
                    Ui.Text(T("Адрес сервера дома (в домашней сети)"), TextSize.Small, muted: true), _local,
                    Ui.Text(T("Адрес из интернета (необязательно)"), TextSize.Small, muted: true), _external,
                    Ui.Text(T("Учётная запись Immich"), TextSize.Small, muted: true), _email, _password, showRow,
                    _error, _signIn, _busy, Demo(),
                    Ui.Text(T("Пароль не сохраняется: сервер выдаёт ключ сессии, он хранится в защищённом хранилище Android."), TextSize.Caption, muted: true),
                },
            },
        };
    }

    /// <summary>"Посмотреть демо" — only in debug builds, and only when the demo library has been copied in.</summary>
    private View Demo()
    {
#if DEBUG
        var demo = Ui.Secondary(T("Посмотреть демо"));
        demo.IsVisible = Phone.DemoAvailable;
        demo.Clicked += async (_, _) =>
        {
            Phone.StartDemo();
            await Phone.ConnectAsync();
            if (Window is { } window)
                window.Page = new AppShell();
        };
        return demo;
#else
        return new ContentView();
#endif
    }

    private async Task SignInAsync()
    {
        _error.IsVisible = false;
        _signIn.IsEnabled = false;
        _busy.IsRunning = true;
        var error = await Phone.SignInAsync(Trim(_local.Text), Trim(_external.Text), (_email.Text ?? "").Trim(), _password.Text ?? "");
        _password.Text = "";
        _busy.IsRunning = false;
        _signIn.IsEnabled = true;
        if (error is not null)
        {
            _error.Text = error;
            _error.IsVisible = true;
            return;
        }
        _ = Phone.SyncAsync();
        _ = App.ArmRemindersAsync();
        if (Window is { } window)
            window.Page = new AppShell();
    }

    private static string Trim(string? url) => (url ?? "").Trim().TrimEnd('/');
}
