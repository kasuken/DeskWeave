using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskWeave.Core.History;

namespace DeskWeave.Widgets;

/// <summary>Hourly CPU bars for the last 24 hours, each colored by the app that used the most CPU in that hour.</summary>
public partial class ActivityHistoryWidget : UserControl
{
    public const int LegendApps = 3;
    private const double BarGap = 2;
    private const double MinimumBar = 2;

    /// <summary>Bars scale to the busiest hour, but never so far that a quiet day looks busy.</summary>
    private const double MinimumScale = 25;

    private static readonly string[] AppBrushes = ["AccentBrush", "MagentaBrush", "YellowBrush"];
    private ActivitySnapshot _snapshot = ActivitySnapshot.Empty;

    public ActivityHistoryWidget()
    {
        InitializeComponent();
        Bars.SizeChanged += (_, _) => Draw();
    }

    public bool HasData => _snapshot.HasData;

    /// <summary>The apps shown in the legend, busiest first, each with its brush resource key.</summary>
    public IReadOnlyList<(string Name, string BrushKey)> LegendEntries { get; private set; } = [];

    public void Update(ActivitySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _snapshot = snapshot;
        LegendEntries = snapshot.Hours
            .SelectMany(hour => hour.Activity?.TopApps ?? [])
            .GroupBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .Select(group => (Name: group.First().Name, Seconds: group.Sum(app => app.CpuSeconds)))
            .OrderByDescending(app => app.Seconds)
            .ThenBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .Take(LegendApps)
            .Select((app, index) => (app.Name, AppBrushes[index]))
            .ToArray();

        var busiest = snapshot.Hours.Where(hour => hour.Activity is not null)
            .MaxBy(hour => hour.Activity!.AverageCpu);
        Busiest.Text = busiest is null
            ? string.Empty
            : $"Busiest {busiest.Start.ToString("HH:00", CultureInfo.InvariantCulture)} · {busiest.Activity!.AverageCpu.ToString("0", CultureInfo.InvariantCulture)}% avg";

        Legend.Children.Clear();
        foreach (var (name, key) in LegendEntries)
        {
            Legend.Children.Add(LegendItem(name, key));
        }

        if (snapshot.Hours.Any(hour => hour.Activity is { } activity && BrushKey(activity.BusiestApp) == "BlueBrush"))
        {
            Legend.Children.Add(LegendItem("Other", "BlueBrush"));
        }

        Draw();
    }

    /// <summary>The brush resource key for an hour's bar.</summary>
    internal string BrushKey(string? busiestApp)
    {
        if (busiestApp is null)
        {
            return "MutedBrush";
        }

        foreach (var (name, key) in LegendEntries)
        {
            if (string.Equals(name, busiestApp, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }

        return "BlueBrush";
    }

    private FrameworkElement LegendItem(string name, string brushKey)
    {
        var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 2) };
        item.Children.Add(new Rectangle
        {
            Width = 8, Height = 8, RadiusX = 2, RadiusY = 2, Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center, Fill = Brush(brushKey),
        });
        item.Children.Add(new TextBlock
        {
            Text = name, MaxWidth = 120, TextTrimming = TextTrimming.CharacterEllipsis,
            Style = (Style)FindResource("Label"),
        });
        return item;
    }

    private void Draw()
    {
        Bars.Children.Clear();
        HourLabels.Children.Clear();
        var hours = _snapshot.Hours;
        var width = Bars.ActualWidth;
        var height = Bars.ActualHeight;
        if (hours.Count == 0 || width <= 0 || height <= 0)
        {
            return;
        }

        var barWidth = Math.Max(1, (width - BarGap * (hours.Count - 1)) / hours.Count);
        var scale = Math.Max(MinimumScale, hours.Max(hour => hour.Activity?.AverageCpu ?? 0));
        for (var index = 0; index < hours.Count; index++)
        {
            var left = index * (barWidth + BarGap);
            var activity = hours[index].Activity;
            var barHeight = activity is null
                ? MinimumBar
                : Math.Max(MinimumBar, activity.AverageCpu / scale * height);
            var bar = new Rectangle
            {
                Width = barWidth,
                Height = Math.Min(height, barHeight),
                RadiusX = 1.5,
                RadiusY = 1.5,
                Fill = Brush(activity is null ? "TrackBrush" : BrushKey(activity.BusiestApp)),
            };
            Canvas.SetLeft(bar, left);
            Canvas.SetTop(bar, height - bar.Height);
            Bars.Children.Add(bar);

            var last = index == hours.Count - 1;
            if (last || index % 6 == 0)
            {
                var label = new TextBlock
                {
                    Text = last ? "now" : hours[index].Start.ToString("HH", CultureInfo.InvariantCulture),
                    Style = (Style)FindResource("Label"),
                    FontSize = 10,
                    Foreground = Brush("DimBrush"),
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Canvas.SetLeft(label, last ? width - label.DesiredSize.Width : left);
                HourLabels.Children.Add(label);
            }
        }
    }

    private Brush Brush(string key) => (Brush)FindResource(key);
}
