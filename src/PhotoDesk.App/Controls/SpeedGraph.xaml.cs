using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using static PhotoDesk.Core.Lang;

namespace PhotoDesk.Controls;

/// <summary>Area chart of transfer speed (MB/s, one sample per second); the newest sample is at the right edge.</summary>
public sealed partial class SpeedGraph : UserControl
{
    private IReadOnlyList<double> _samples = [];
    private int _capacity = 180;

    public SpeedGraph()
    {
        InitializeComponent();
    }

    public string Caption
    {
        get => CaptionText.Text;
        set => CaptionText.Text = value;
    }

    public double GraphHeight
    {
        get => Frame.Height;
        set => Frame.Height = value;
    }

    public void Draw(IReadOnlyList<double> samples, int capacity)
    {
        _samples = samples;
        _capacity = Math.Max(2, capacity);
        Render();
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => Render();

    private void Render()
    {
        var w = Surface.ActualWidth;
        var h = Surface.ActualHeight;
        if (w <= 0 || h <= 0)
            return;
        var peak = _samples.Count == 0 ? 0 : _samples.Max();
        var max = Math.Max(1, peak) * 1.15;
        MaxText.Text = _samples.Count == 0 ? "" : F("макс. {0:0.0} МБ/с", peak);

        foreach (var (line, fraction) in new[] { (GridLine1, 1 / 3.0), (GridLine2, 2 / 3.0) })
        {
            line.X1 = 0; line.X2 = w;
            line.Y1 = line.Y2 = h * fraction;
        }

        var step = w / (_capacity - 1);
        var offset = _capacity - _samples.Count;
        var points = new PointCollection();
        var area = new PointCollection();
        for (var i = 0; i < _samples.Count; i++)
        {
            var pt = new Point((offset + i) * step, h - _samples[i] / max * (h - 8));
            points.Add(pt);
            area.Add(pt);
        }
        if (_samples.Count > 0)
        {
            area.Add(new Point((offset + _samples.Count - 1) * step, h));
            area.Add(new Point(offset * step, h));
        }
        Line.Points = points;
        Fill.Points = area;
    }
}
