using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.Core.Settings;
using PhotoDesk.Services;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>First run: sign in to Immich. Only user-entered addresses are used.</summary>
public sealed partial class WelcomePage : Page, IBackHandler
{
    public WelcomePage()
    {
        InitializeComponent();
        Logo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var s = AppServices.Settings.Current;
        LocalUrlBox.Text = s.LocalUrl;
        ExternalUrlBox.Text = s.ExternalUrl;
        EmailBox.Text = s.Email;
        ServerExpander.IsExpanded = true;
        (EmailBox.Text.Length == 0 ? (Control)EmailBox : PasswordBox).Focus(FocusState.Programmatic);
    }

    /// <summary>Nothing to go back to before signing in.</summary>
    public bool TryGoBack() => true;

    private void PasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
            SignIn_Click(sender, e);
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        if (!SignInButton.IsEnabled)
            return;
        SignInButton.IsEnabled = false;
        Busy.IsActive = true;
        ErrorBar.IsOpen = false;
        try
        {
            var (_, error) = await SignIn.RunAsync(LocalUrlBox.Text.Trim(), ExternalUrlBox.Text.Trim(), EmailBox.Text.Trim(), PasswordBox.Password);
            if (error is not null)
            {
                ErrorBar.Message = error;
                ErrorBar.IsOpen = true;
                if (error.StartsWith(T("Сервер"), StringComparison.Ordinal) || error.StartsWith(T("Укажите хотя"), StringComparison.Ordinal))
                    ServerExpander.IsExpanded = true;
                return;
            }
            PasswordBox.Password = "";
            await App.Window!.FinishWelcomeAsync();
        }
        finally
        {
            PasswordBox.Password = "";
            SignInButton.IsEnabled = true;
            Busy.IsActive = false;
        }
    }
}
