using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls.Shapes;
using PhotoDesk.Core.Immich;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Mobile.Pages;

/// <summary>A list item whose picture arrives later.</summary>
public abstract class Item : INotifyPropertyChanged
{
    private ImageSource? _picture;

    public ImageSource? Picture
    {
        get => _picture;
        set
        {
            _picture = value;
            Changed();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A colour for the light and the dark theme.</summary>
public readonly record struct Tone(Color Light, Color Dark)
{
    public Tone(string light, string dark) : this(Color.FromArgb(light), Color.FromArgb(dark)) { }

    /// <summary>The colour of the theme the phone is in now (for places that cannot follow a change, such as Android views).</summary>
    public Color Now => Application.Current?.RequestedTheme == AppTheme.Dark ? Dark : Light;
}

/// <summary>
/// The colours of the app, by role (as in Material 3) — the only place they are written down. Screens ask for a role
/// ("text on the surface", "a muted line"), never for a hex value, so light, dark and later changes stay in one spot.
/// Resources/Styles/Colors.xaml repeats them for the XAML styles: keep the two alike.
/// </summary>
public static class Theme
{
    /// <summary>Accents: links, switches, the selected tab, a line that must be noticed.</summary>
    public static readonly Tone Primary = new("#4F46E5", "#A5B4FC");
    /// <summary>Filled buttons and bars: the same indigo in both themes, so white icons on it always read.</summary>
    public static readonly Tone Brand = new("#4F46E5", "#4F46E5");
    public static readonly Tone OnBrand = new("#FFFFFF", "#FFFFFF");
    public static readonly Tone PrimaryContainer = new("#E0E7FF", "#312E81");
    public static readonly Tone OnPrimaryContainer = new("#1E1B4B", "#E0E7FF");

    /// <summary>The page.</summary>
    public static readonly Tone Surface = new("#FBFBFE", "#121216");
    /// <summary>Cards on the page.</summary>
    public static readonly Tone SurfaceContainer = new("#FFFFFF", "#1E1E24");
    /// <summary>Something a step above a card: an empty picture, a search field.</summary>
    public static readonly Tone SurfaceContainerHigh = new("#ECECF3", "#2A2A31");
    public static readonly Tone OnSurface = new("#1B1B21", "#E6E4EC");
    /// <summary>Secondary text: hints, counts, dates.</summary>
    public static readonly Tone OnSurfaceVariant = new("#5F6170", "#A9AAB6");
    public static readonly Tone Outline = new("#C4C5D0", "#4A4A54");
    /// <summary>Hairlines: card borders, dividers.</summary>
    public static readonly Tone OutlineVariant = new("#E4E4EC", "#2E2E36");

    public static readonly Tone Error = new("#BA1A1A", "#FFB4AB");

    /// <summary>The snackbar: dark on a light page, light on a dark one.</summary>
    public static readonly Tone InverseSurface = new("#303036", "#E6E4EC");
    public static readonly Tone InverseOnSurface = new("#F2F0F7", "#303036");
    public static readonly Tone InversePrimary = new("#C3C0FF", "#4F46E5");

    /// <summary>Unselected tab icons and titles.</summary>
    public static readonly Tone TabUnselected = new("#6B6D7A", "#8E8F9B");
}

/// <summary>The type scale: every text in the app is one of these sizes.</summary>
public static class TextSize
{
    /// <summary>The big title of a screen.</summary>
    public const double Headline = 24;
    /// <summary>Section headers, names in lists.</summary>
    public const double Title = 18;
    /// <summary>Ordinary text and buttons.</summary>
    public const double Body = 16;
    /// <summary>Second lines, hints, dates.</summary>
    public const double Small = 14;
    /// <summary>Badges and tiny captions.</summary>
    public const double Caption = 12;
}

/// <summary>Spacing: margins and gaps are multiples of 4.</summary>
public static class Space
{
    public const double XS = 4;
    public const double S = 8;
    public const double M = 12;
    /// <summary>The screen's side margin.</summary>
    public const double L = 16;
    public const double XL = 24;
}

/// <summary>Small builders for the code-made screens, so they look alike.</summary>
public static class Ui
{
    /// <summary>Colours an element's property by a theme role, following the phone's light or dark theme as it changes.</summary>
    public static T Paint<T>(this T element, BindableProperty property, Tone tone) where T : BindableObject
    {
        element.SetAppThemeColor(property, tone.Light, tone.Dark);
        return element;
    }

    public static Label Title(string text) =>
        new Label { Text = text, FontSize = TextSize.Headline, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, Space.XS, 0, 0) }
            .Paint(Label.TextColorProperty, Theme.OnSurface);

    public static Label Text(string text, double size = TextSize.Body, bool muted = false) =>
        new Label { Text = text, FontSize = size, LineBreakMode = LineBreakMode.WordWrap }
            .Paint(Label.TextColorProperty, muted ? Theme.OnSurfaceVariant : Theme.OnSurface);

    public static Border Card(View content) =>
        new Border { Content = content, Padding = new Thickness(Space.L - 2), StrokeThickness = 1, StrokeShape = new RoundRectangle { CornerRadius = 16 } }
            .Paint(VisualElement.BackgroundColorProperty, Theme.SurfaceContainer)
            .Paint(Border.StrokeProperty, Theme.OutlineVariant);

    /// <summary>The grey of an empty picture, light or dark.</summary>
    public static void Placeholder(VisualElement view) => view.Paint(VisualElement.BackgroundColorProperty, Theme.SurfaceContainerHigh);

    /// <summary>A round picture (faces), bound to <see cref="Item.Picture"/>.</summary>
    public static Border Round(double size)
    {
        var image = new Image { Aspect = Aspect.AspectFill, WidthRequest = size, HeightRequest = size };
        image.SetBinding(Image.SourceProperty, nameof(Item.Picture));
        return new Border
        {
            Content = image,
            WidthRequest = size,
            HeightRequest = size,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = size / 2 },
        }.Also(Placeholder);
    }

    /// <summary>The main action of a screen: filled. One per screen.</summary>
    public static Button Primary(string text, string? icon = null) =>
        new Button
        {
            Text = text, CornerRadius = 24, FontSize = TextSize.Body, FontAttributes = FontAttributes.Bold, HeightRequest = 50,
            BorderWidth = 0, ImageSource = icon, ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 10),
        }.Paint(VisualElement.BackgroundColorProperty, Theme.Brand).Paint(Button.TextColorProperty, Theme.OnBrand);

    /// <summary>Other actions: outlined.</summary>
    public static Button Secondary(string text, string? icon = null) =>
        new Button
        {
            Text = text, BackgroundColor = Colors.Transparent, BorderWidth = 1, CornerRadius = 24, FontSize = TextSize.Body, HeightRequest = 46,
            ImageSource = icon, ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 10),
        }.Paint(Button.TextColorProperty, Theme.Primary).Paint(Button.BorderColorProperty, Theme.Outline);

    /// <summary>A quiet action in a line of text ("Очистить"): no frame, accent text.</summary>
    public static Button TextButton(string text) =>
        new Button { Text = text, BackgroundColor = Colors.Transparent, BorderWidth = 0, FontSize = TextSize.Small, FontAttributes = FontAttributes.Bold, Padding = new Thickness(Space.M, 0) }
            .Paint(Button.TextColorProperty, Theme.Primary);

    /// <summary>A round icon-only button (rotate, back, share). 48 by default: the smallest a finger hits reliably.</summary>
    public static ImageButton Icon(string icon, double size = 48) => new()
    {
        Source = icon, WidthRequest = size, HeightRequest = size, Padding = new Thickness(size * 0.25),
        BackgroundColor = Colors.Transparent, CornerRadius = (int)(size / 2),
    };

    /// <summary>A turning wheel in the accent colour.</summary>
    public static ActivityIndicator Wheel(bool running = false) =>
        new ActivityIndicator { IsRunning = running }.Paint(ActivityIndicator.ColorProperty, Theme.Primary);

    /// <summary>A switch in the accent colour.</summary>
    public static Switch Toggle(bool on) => new Switch { IsToggled = on }.Paint(Microsoft.Maui.Controls.Switch.OnColorProperty, Theme.Primary);

    /// <summary>A check box in the accent colour.</summary>
    public static CheckBox Check(bool on) => new CheckBox { IsChecked = on }.Paint(CheckBox.ColorProperty, Theme.Primary);

    /// <summary>
    /// An accent line icon that follows the theme: Resources/Images/ic_{name}_l.svg in the light theme, ic_{name}_d.svg
    /// in the dark (a plain black icon would vanish on a dark page).
    /// </summary>
    public static T Themed<T>(this T view, BindableProperty source, string name) where T : BindableObject
    {
        view.SetAppTheme<ImageSource>(source, ImageSource.FromFile($"ic_{name}_l.png"), ImageSource.FromFile($"ic_{name}_d.png"));
        return view;
    }

    public static Image ThemedIcon(string name, double size = 24) =>
        new Image { WidthRequest = size, HeightRequest = size, VerticalOptions = LayoutOptions.Center }.Themed(Image.SourceProperty, name);

    /// <summary>Makes a view a button: a tap runs <paramref name="action"/>, with a short dimming as the finger's feedback.</summary>
    public static T OnTap<T>(this T view, Func<Task> action) where T : View
    {
        var busy = false;
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) =>
        {
            if (busy)
                return;
            busy = true;
            try
            {
                await view.FadeToAsync(0.55, 50);
                _ = view.FadeToAsync(1, 150);
                await action();
            }
            finally
            {
                busy = false;
            }
        };
        view.GestureRecognizers.Add(tap);
        return view;
    }

    /// <summary>A group of list rows under a small accent header, on one rounded card.</summary>
    public static View Section(string title, params ListRow[] rows)
    {
        var list = new VerticalStackLayout();
        for (var i = 0; i < rows.Length; i++)
        {
            rows[i].HasDivider = i > 0;
            list.Add(rows[i]);
        }
        var card = new Border { Content = list, StrokeThickness = 0, Padding = 0, StrokeShape = new RoundRectangle { CornerRadius = 16 } }
            .Paint(VisualElement.BackgroundColorProperty, Theme.SurfaceContainer);
        var header = new Label { Text = title, FontSize = TextSize.Small, FontAttributes = FontAttributes.Bold, Margin = new Thickness(Space.XS, 0) }
            .Paint(Label.TextColorProperty, Theme.Primary);
        return new VerticalStackLayout { Spacing = Space.S, Children = { header, card } };
    }

    /// <summary>A quick-access tile ("Избранное", "Корзина"): an accent icon and a word on a tinted rounded plate.</summary>
    public static View Pill(string icon, string text, Func<Task> action)
    {
        var grid = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = Space.M };
        grid.Add(ThemedIcon(icon));
        grid.Add(new Label { Text = text, FontSize = TextSize.Body, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation }
            .Paint(Label.TextColorProperty, Theme.OnSurface), 1);
        return new Border
        {
            Content = grid, StrokeThickness = 0, Padding = new Thickness(Space.L, 0), HeightRequest = 56,
            StrokeShape = new RoundRectangle { CornerRadius = 16 },
        }.Paint(VisualElement.BackgroundColorProperty, Theme.SurfaceContainerHigh).OnTap(action);
    }

    /// <summary>A round badge with the first letter of a name: the account in the header.</summary>
    public static Border Avatar(string name, double size = 36)
    {
        var letter = new Label
        {
            Text = name.Trim() is { Length: > 0 } n ? char.ToUpper(n[0]).ToString() : "?",
            FontSize = size * 0.45, FontAttributes = FontAttributes.Bold,
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
        }.Paint(Label.TextColorProperty, Theme.OnPrimaryContainer);
        return new Border
        {
            Content = letter, WidthRequest = size, HeightRequest = size, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = size / 2 },
        }.Paint(VisualElement.BackgroundColorProperty, Theme.PrimaryContainer);
    }

    /// <summary>
    /// What went wrong, in words a person understands — never an exception's own text when it can be helped:
    /// no connection, a slow server, an expired session.
    /// </summary>
    public static string Problem(Exception ex) => ex switch
    {
        ImmichApiException { Status: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            T("Сервер не узнал вас — войдите заново в разделе «Ещё»."),
        ImmichApiException { Status: HttpStatusCode.NotFound } => T("На сервере этого уже нет — обновите библиотеку."),
        ImmichApiException { Status: >= HttpStatusCode.InternalServerError } => T("Сервер Immich ответил ошибкой. Попробуйте чуть позже."),
        TaskCanceledException or TimeoutException => T("Сервер долго не отвечает. Попробуйте ещё раз."),
        HttpRequestException or SocketException or WebException or IOException => T("Нет связи с сервером Immich. Проверьте интернет и попробуйте ещё раз."),
        UnauthorizedAccessException or PermissionException => T("Нет разрешения. Его можно дать в настройках Android → Приложения → PhotoDesk."),
        AggregateException { InnerException: { } inner } => Problem(inner),
        _ when ex.InnerException is HttpRequestException or SocketException or IOException => Problem(ex.InnerException),
        _ => string.IsNullOrWhiteSpace(ex.Message) ? T("Что-то пошло не так. Попробуйте ещё раз.") : ex.Message,
    };
}

/// <summary>
/// What a screen shows instead of an empty list: an icon, a title, a line of explanation and, if there is something
/// to do about it, a button — or a wheel while the content is on its way.
/// </summary>
public sealed class EmptyState : ContentView
{
    private readonly Image _icon = new() { WidthRequest = 56, HeightRequest = 56, Opacity = 0.8, HorizontalOptions = LayoutOptions.Center };
    private readonly ActivityIndicator _wheel = Ui.Wheel();
    private readonly Label _title = new Label
    {
        FontSize = TextSize.Title, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center,
    }.Paint(Label.TextColorProperty, Theme.OnSurface);
    private readonly Label _text = new Label
    {
        FontSize = TextSize.Small, HorizontalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap,
    }.Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
    private readonly Button _action = Ui.Secondary("");
    private Func<Task>? _onAction;

    public EmptyState()
    {
        _wheel.WidthRequest = _wheel.HeightRequest = 48;
        _action.HorizontalOptions = LayoutOptions.Center;
        _action.Padding = new Thickness(Space.XL, 0);
        _action.Clicked += async (_, _) =>
        {
            if (_onAction is { } run)
                await run();
        };
        Padding = new Thickness(Space.XL * 1.5, Space.XL * 2);
        Content = new VerticalStackLayout
        {
            Spacing = Space.M,
            VerticalOptions = LayoutOptions.Center,
            Children = { _icon, _wheel, _title, _text, _action },
        };
        IsVisible = false;
    }

    /// <summary>Shows the message; <paramref name="icon"/> is a theme icon's name ("people"); <paramref name="action"/> adds a button (say, "Повторить").</summary>
    public EmptyState Show(string? icon, string title, string text = "", string? action = null, Func<Task>? onAction = null)
    {
        if (icon is not null)
            _icon.Themed(Image.SourceProperty, icon);
        _icon.IsVisible = icon is not null;
        _wheel.IsVisible = _wheel.IsRunning = false;
        Fill(title, text, action, onAction);
        return this;
    }

    /// <summary>A wheel and a line: the content is being loaded.</summary>
    public EmptyState Busy(string title, string text = "")
    {
        _icon.IsVisible = false;
        _wheel.IsVisible = _wheel.IsRunning = true;
        Fill(title, text, null, null);
        return this;
    }

    public void Hide()
    {
        _wheel.IsRunning = false;
        IsVisible = false;
    }

    private void Fill(string title, string text, string? action, Func<Task>? onAction)
    {
        _title.Text = title;
        _text.Text = text;
        _text.IsVisible = text.Length > 0;
        _action.Text = action ?? "";
        _action.IsVisible = action is not null;
        _onAction = onAction;
        IsVisible = true;
    }
}

/// <summary>
/// A line of a list (settings, places): an accent icon, a title with an optional second line, and on the right a switch,
/// a value or a chevron. The whole line is the target: a tap runs <see cref="Clicked"/>, or flips the switch.
/// </summary>
public sealed class ListRow : ContentView
{
    private readonly Label _title = new Label { FontSize = TextSize.Body, LineBreakMode = LineBreakMode.WordWrap }.Paint(Label.TextColorProperty, Theme.OnSurface);
    private readonly Label _detail = new Label { FontSize = TextSize.Small, LineBreakMode = LineBreakMode.WordWrap, IsVisible = false }
        .Paint(Label.TextColorProperty, Theme.OnSurfaceVariant);
    private readonly BoxView _divider = new BoxView { HeightRequest = 1, Margin = new Thickness(56, 0, 0, 0), IsVisible = false }
        .Paint(BoxView.ColorProperty, Theme.OutlineVariant);

    /// <summary>A tap on the line (not set: a tap flips the switch on the right, if there is one).</summary>
    public Func<Task>? Clicked { get; set; }

    public ListRow(string? icon, string title, string? detail = null, View? trailing = null, bool chevron = false)
    {
        _title.Text = title;
        Detail = detail;
        var line = new Grid
        {
            Padding = new Thickness(Space.L, Space.M),
            MinimumHeightRequest = 56,
            ColumnSpacing = Space.L,
            ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
        };
        if (icon is not null)
            line.Add(Ui.ThemedIcon(icon));
        line.Add(new VerticalStackLayout { Spacing = 2, VerticalOptions = LayoutOptions.Center, Children = { _title, _detail } }, 1);
        if (chevron)
            trailing = Ui.ThemedIcon("chevron", 20).Also(i => i.Opacity = 0.6);
        if (trailing is not null)
        {
            trailing.VerticalOptions = LayoutOptions.Center;
            line.Add(trailing, 2);
        }
        line.OnTap(async () =>
        {
            if (Clicked is { } run)
                await run();
            else if (trailing is Switch toggle && toggle.IsEnabled)
                toggle.IsToggled = !toggle.IsToggled;
        });
        Content = new VerticalStackLayout { Children = { _divider, line } };
    }

    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    /// <summary>The second line; empty hides it.</summary>
    public string? Detail
    {
        get => _detail.Text;
        set
        {
            _detail.Text = value;
            _detail.IsVisible = !string.IsNullOrEmpty(value);
        }
    }

    /// <summary>A line above the row, separating it from the previous one (set by <see cref="Ui.Section"/>).</summary>
    public bool HasDivider
    {
        get => _divider.IsVisible;
        set => _divider.IsVisible = value;
    }

    /// <summary>A destructive action ("Выйти"): the title in the error colour.</summary>
    public ListRow Danger()
    {
        _title.Paint(Label.TextColorProperty, Theme.Error);
        return this;
    }
}

/// <summary>Filter chips in a row ("Все · Мои · Доступные мне"): one is chosen — filled; the others are outlined.</summary>
public sealed class ChipBar : HorizontalStackLayout
{
    private readonly List<Button> _chips = [];
    private int _index;

    /// <summary>Raised when the user picks another chip.</summary>
    public event Action<int>? Selected;

    public ChipBar(params string[] texts)
    {
        Spacing = Space.S;
        for (var i = 0; i < texts.Length; i++)
        {
            var index = i;
            var chip = new Button { Text = texts[i], FontSize = TextSize.Small, CornerRadius = 16, HeightRequest = 36, Padding = new Thickness(Space.L, 0), BorderWidth = 1 };
            chip.Clicked += (_, _) =>
            {
                if (index == _index)
                    return;
                Index = index;
                Selected?.Invoke(index);
            };
            _chips.Add(chip);
            Add(chip);
        }
        Index = 0;
    }

    public int Index
    {
        get => _index;
        set
        {
            _index = value;
            for (var i = 0; i < _chips.Count; i++)
            {
                var on = i == value;
                _chips[i].Paint(VisualElement.BackgroundColorProperty, on ? Theme.PrimaryContainer : Theme.Surface)
                    .Paint(Button.TextColorProperty, on ? Theme.OnPrimaryContainer : Theme.OnSurfaceVariant)
                    .Paint(Button.BorderColorProperty, on ? Theme.PrimaryContainer : Theme.Outline);
            }
        }
    }
}

public static class GridExtensions
{
    /// <summary>Runs <paramref name="action"/> on the element and returns it (for building in one expression).</summary>
    public static T Also<T>(this T element, Action<T> action)
    {
        action(element);
        return element;
    }

    /// <summary>Adds a view to a column and returns the grid (for building layouts in one expression).</summary>
    public static Grid WithColumn(this Grid grid, View view, int column)
    {
        grid.Add(view, column);
        return grid;
    }
}
