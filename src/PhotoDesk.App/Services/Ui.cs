using Microsoft.UI.Xaml;

namespace PhotoDesk.Services;

/// <summary>Small helpers for x:Bind function bindings.</summary>
public static class Ui
{
    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Thickness SelectionBorder(bool selected) => new(selected ? 3 : 0);

    public static double SelectionDim(bool selected) => selected ? 0.8 : 1;

    public static double SelectionOpacity(bool selected) => selected ? 1 : 0;

    public static string SuggestionGlyph(Core.Library.SuggestionKind kind) => kind switch
    {
        Core.Library.SuggestionKind.Person => "",
        Core.Library.SuggestionKind.Place => "",
        _ => "",
    };
}
