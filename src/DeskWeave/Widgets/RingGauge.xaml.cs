using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;

namespace DeskWeave.Widgets;

/// <summary>A circular percentage gauge drawn clockwise from the top, with the value in the center and a label below.</summary>
public partial class RingGauge : UserControl
{
    private const double Diameter = 56;
    private const double Thickness = 5;

    public RingGauge() => InitializeComponent();

    public string Label
    {
        get => LabelText.Text;
        set => LabelText.Text = value;
    }

    public double? Value { get; private set; }

    public string Text => ValueText.Text;

    public void Update(double? percent, Brush brush)
    {
        Value = percent is { } value && double.IsFinite(value) ? Math.Clamp(value, 0, 100) : null;
        ValueText.Text = Formatting.Percent(Value);
        ValueText.Foreground = (Brush)FindResource(Value is null ? "MutedBrush" : "BrightForegroundBrush");
        Arc.Stroke = brush;
        Arc.Data = ArcGeometry(Value);
    }

    internal static Geometry? ArcGeometry(double? percent)
    {
        if (percent is not { } value || value <= 0)
        {
            return null;
        }

        // Ellipse strokes are drawn inside their bounds, so the arc follows the same center line as the track.
        var radius = (Diameter - Thickness) / 2;
        var center = new Point(Diameter / 2, Diameter / 2);
        Geometry geometry;
        if (value >= 99.95)
        {
            geometry = new EllipseGeometry(center, radius, radius);
        }
        else
        {
            var angle = value / 100 * 360;
            var radians = (angle - 90) * Math.PI / 180;
            var figure = new PathFigure { StartPoint = new Point(center.X, center.Y - radius), IsClosed = false };
            figure.Segments.Add(new ArcSegment(
                new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians)),
                new Size(radius, radius), 0, angle > 180, SweepDirection.Clockwise, isStroked: true));
            geometry = new PathGeometry([figure]);
        }

        geometry.Freeze();
        return geometry;
    }
}
