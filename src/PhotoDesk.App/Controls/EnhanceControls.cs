using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PhotoDesk.Core.Editing;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Controls;

/// <summary>
/// The enhancement settings as controls: the automatic fixes (colour, contrast, dust) and the sliders, plus
/// "Auto" and "Reset". Changes are reported through the callback.
/// </summary>
public sealed class EnhanceControls
{
    private readonly Action<Enhancement> _changed;
    private readonly List<(CheckBox Box, Func<Enhancement, bool> Get)> _checks = [];
    private readonly List<(Slider Slider, Func<Enhancement, double> Get)> _sliders = [];
    private bool _updating;

    public EnhanceControls(Enhancement initial, Action<Enhancement> changed, Enhancement? cameraCorrection = null)
    {
        Value = initial;
        _changed = changed;
        var panel = new StackPanel { Spacing = 6 };

        panel.Children.Add(Heading(T("Автоматически")));
        Check(panel, T("Цвет (убрать выцветание и налёт)"), e => e.AutoColor, (e, v) => e with { AutoColor = v });
        Check(panel, T("Контраст"), e => e.AutoContrast, (e, v) => e with { AutoContrast = v });
        Check(panel, T("Убрать пыль и точки"), e => e.RemoveDust, (e, v) => e with { RemoveDust = v });

        var heading = Heading(T("Вручную"));
        heading.Margin = new Thickness(0, 8, 0, 0);
        panel.Children.Add(heading);
        Slide(panel, T("Яркость"), e => e.Exposure, (e, v) => e with { Exposure = v });
        Slide(panel, T("Контраст"), e => e.Contrast, (e, v) => e with { Contrast = v });
        Slide(panel, T("Света"), e => e.Highlights, (e, v) => e with { Highlights = v });
        Slide(panel, T("Тени"), e => e.Shadows, (e, v) => e with { Shadows = v });
        Slide(panel, T("Насыщенность"), e => e.Saturation, (e, v) => e with { Saturation = v });
        Slide(panel, T("Теплота"), e => e.Temperature, (e, v) => e with { Temperature = v });
        Slide(panel, T("Оттенок (зелёный ↔ пурпурный)"), e => e.Tint, (e, v) => e with { Tint = v });
        Slide(panel, T("Резкость"), e => e.Sharpness, (e, v) => e with { Sharpness = v }, min: 0);

        var buttons = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        var auto = new Button { Content = cameraCorrection is null ? T("✨ Авто") : T("Автокоррекция"), HorizontalAlignment = HorizontalAlignment.Stretch };
        ToolTipService.SetToolTip(auto, cameraCorrection is null ? T("Автоматические настройки для старого отпечатка") : T("Автокоррекция света и цвета"));
        auto.Click += (_, _) => SetAndReport(cameraCorrection ?? Enhancement.Auto);
        var reset = new Button { Content = cameraCorrection is null ? T("Сбросить всё") : T("Сбросить"), HorizontalAlignment = HorizontalAlignment.Stretch };
        reset.Click += (_, _) => SetAndReport(new Enhancement());
        Grid.SetColumn(reset, 1);
        buttons.Children.Add(auto);
        buttons.Children.Add(reset);
        if (cameraCorrection is null)
            panel.Children.Add(buttons);
        else
            panel.Children.Insert(0, buttons);
        View = panel;
    }

    public UIElement View { get; }

    public Enhancement Value { get; private set; }

    /// <summary>Shows other settings without reporting a change.</summary>
    public void Set(Enhancement value)
    {
        _updating = true;
        Value = value;
        foreach (var (box, get) in _checks) box.IsChecked = get(value);
        foreach (var (slider, get) in _sliders) slider.Value = get(value) * 100;
        _updating = false;
    }

    private void SetAndReport(Enhancement value)
    {
        Set(value);
        _changed(value);
    }

    private void Change(Func<Enhancement, Enhancement> change)
    {
        if (_updating)
            return;
        Value = change(Value);
        _changed(Value);
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = FontWeights.SemiBold };

    private void Check(StackPanel panel, string text, Func<Enhancement, bool> get, Func<Enhancement, bool, Enhancement> set)
    {
        var box = new CheckBox { Content = text, IsChecked = get(Value) };
        box.Click += (_, _) => Change(e => set(e, box.IsChecked == true));
        _checks.Add((box, get));
        panel.Children.Add(box);
    }

    private void Slide(StackPanel panel, string text, Func<Enhancement, double> get, Func<Enhancement, double, Enhancement> set, double min = -100)
    {
        var slider = new Slider { Header = text, Minimum = min, Maximum = 100, StepFrequency = 1, Value = get(Value) * 100 };
        slider.ValueChanged += (_, args) => Change(e => set(e, args.NewValue / 100));
        _sliders.Add((slider, get));
        panel.Children.Add(slider);
    }
}
