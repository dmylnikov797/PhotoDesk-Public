using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using PhotoDesk.ViewModels;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Views;

/// <summary>Stand-in for menu sections that are planned for later stages.</summary>
public sealed partial class PlaceholderPage : Page
{
    public PlaceholderPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        if (e.Parameter is not PlaceholderArgs args)
            return;
        Glyph.Glyph = args.Glyph;
        TitleText.Text = args.Title;
        BodyText.Text = args.Text;
    }
}

public static class Placeholders
{
    public static PlaceholderArgs Sharing { get; } = new("sharing", "", T("Общие"),
        T("Общие альбомы, партнёры и ссылки, которыми вы поделились."));

    public static PlaceholderArgs Locked { get; } = new("locked", "", T("Личная папка"),
        T("Фото, скрытые PIN-кодом. Для доступа понадобится ввод PIN-кода Immich."));
}
