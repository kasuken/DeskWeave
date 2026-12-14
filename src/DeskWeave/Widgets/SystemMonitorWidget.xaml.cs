using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;
using DeskWeave.Services;

namespace DeskWeave.Widgets;

public partial class SystemMonitorWidget : UserControl
{
    /// <summary>90 seconds of history at the 2 second sample interval.</summary>
    public const int HistoryLength = 45;

    private readonly MetricHistory _cpuHistory = new(HistoryLength);

    public SystemMonitorWidget()
    {
        InitializeComponent();
        CpuHistory.SizeChanged += (_, _) => DrawHistory();
    }

    public void Update(SystemSample sample)
    {
        LogicalProcessors.Text = $"{sample.LogicalProcessors} logical CPUs";

        SetMeter(CpuMeter, CpuValue, sample.Cpu);
        _cpuHistory.Add(sample.Cpu);
        DrawHistory();

        SetMeter(RamMeter, RamValue, sample.Memory?.Percent);
        RamDetail.Text = sample.Memory is { } memory
            ? $"{Formatting.Bytes(memory.Used)} / {Formatting.Bytes(memory.Total)}"
            : Formatting.Unavailable;

        if (sample.Disk is { } disk)
        {
            DiskLabel.Text = disk.Path;
            SetMeter(DiskMeter, DiskValue, disk.Percent);
            DiskDetail.Text = $"{Formatting.Bytes(disk.Available)} free of {Formatting.Bytes(disk.Total)}";
            DiskIo.Text = $"R {Formatting.Rate(disk.ReadRate)}   W {Formatting.Rate(disk.WriteRate)}";
        }
        else
        {
            SetMeter(DiskMeter, DiskValue, null);
            DiskDetail.Text = DiskIo.Text = Formatting.Unavailable;
        }

        CpuTemp.Text = Formatting.Temperature(sample.CpuTemperature);
        CpuTemp.Foreground = TemperatureBrush(sample.CpuTemperature);
        SsdTemp.Text = Formatting.Temperature(sample.SsdTemperature);
        UpdateFans(sample.Fans);
        Accelerators.ItemsSource = sample.Accelerators
            .Select(a => new AcceleratorCard(a.Name, a.Kind, AcceleratorPresentation.Rows(a)))
            .Where(card => card.Rows.Count != 0).ToArray();

        var network = sample.Network;
        var connectedBrush = Brush(network.Connected ? "GreenBrush" : "MutedBrush");
        NetDot.Foreground = connectedBrush;
        NetKind.Foreground = connectedBrush;
        NetKind.Text = network.Kind;
        NetName.Text = network.Name;
        NetAddress.Text = network.Connected ? $"{network.Address}  ·  {network.Interface}" : string.Empty;
        NetDown.Text = " " + Formatting.Rate(network.Download);
        NetUp.Text = " " + Formatting.Rate(network.Upload);
    }

    public sealed record AcceleratorCard(string Name, string Kind, IReadOnlyList<AcceleratorRow> Rows);

    private void UpdateFans(IEnumerable<FanSample> fans)
    {
        var index = 0;
        var rows = FanRows.Children;
        foreach (var fan in fans)
        {
            if (index == rows.Count) rows.Add(new FanRow());
            ((FanRow)rows[index++]).Update(fan);
        }
        if (index < rows.Count) rows.RemoveRange(index, rows.Count - index);
        FanSection.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetMeter(ProgressBar meter, TextBlock value, double? percent)
    {
        meter.Value = percent ?? 0;
        meter.Foreground = percent switch
        {
            >= 90 => Brush("RedBrush"),
            >= 75 => Brush("YellowBrush"),
            _ => Brush("AccentBrush"),
        };
        value.Text = Formatting.Percent(percent);
    }

    private Brush TemperatureBrush(double? celsius) => celsius switch
    {
        >= 90 => Brush("RedBrush"),
        >= 75 => Brush("YellowBrush"),
        _ => Brush("ForegroundBrush"),
    };

    private Brush Brush(string key) => (Brush)FindResource(key);

    private void DrawHistory()
    {
        var width = CpuHistory.ActualWidth;
        var height = CpuHistory.ActualHeight;
        var samples = _cpuHistory.Samples.ToArray();
        var line = new PointCollection(samples.Length);
        var area = new PointCollection(samples.Length + 2);
        if (width <= 0 || height <= 0 || samples.Length == 0)
        {
            CpuLine.Points = line;
            CpuArea.Points = area;
            return;
        }

        // Right-aligned so the newest sample is always at the right edge.
        var step = width / (HistoryLength - 1);
        var start = width - (samples.Length - 1) * step;
        for (var i = 0; i < samples.Length; i++)
        {
            line.Add(new Point(start + i * step, height - 2 - samples[i] / 100 * (height - 4)));
        }

        area.Add(new Point(start, height));
        foreach (var point in line)
        {
            area.Add(point);
        }

        area.Add(new Point(width, height));
        CpuLine.Points = line;
        CpuArea.Points = area;
    }
}
