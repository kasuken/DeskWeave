using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;
using DeskWeave.Core.Power;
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

        CpuRing.Update(sample.Cpu, LoadBrush(sample.Cpu, "AccentBrush"));
        _cpuHistory.Add(sample.Cpu);
        DrawHistory();

        RamRing.Update(sample.Memory?.Percent, LoadBrush(sample.Memory?.Percent, "BlueBrush"));
        UpdateMemory(sample.Memory);

        if (sample.Disk is { } disk)
        {
            DiskRing.Label = disk.Path.TrimEnd('\\');
            DiskRing.Update(disk.Percent, LoadBrush(disk.Percent, "MagentaBrush"));
        }
        else
        {
            DiskRing.Update(null, Brush("MagentaBrush"));
        }

        UpdateDrives(sample.Drives);

        UpdateBattery(sample.Battery);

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
        SetLine(NetToday, sample.NetworkToday is { } today
            ? $"Today ↓ {Formatting.Bytes(today.Received)}  ↑ {Formatting.Bytes(today.Sent)}"
            : null);
    }

    public sealed record AcceleratorCard(string Name, string Kind, IReadOnlyList<AcceleratorRow> Rows);

    /// <summary>Updates rows in place, like the fans, so the panel is not rebuilt every sample.</summary>
    private void UpdateDrives(IReadOnlyList<DiskSample> drives)
    {
        var rows = DriveRows.Children;
        for (var index = 0; index < drives.Count; index++)
        {
            if (index == rows.Count) rows.Add(new DriveRow());
            ((DriveRow)rows[index]).Update(drives[index], LoadBrush(drives[index].Percent, "MagentaBrush"));
        }

        if (drives.Count < rows.Count) rows.RemoveRange(drives.Count, rows.Count - drives.Count);
        DrivesUnavailable.Visibility = drives.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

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

    private void UpdateMemory(MemorySample? memory)
    {
        if (memory is null)
        {
            RamDetail.Text = Formatting.Unavailable;
            SetLine(RamCompressed, null);
            SetLine(RamCommit, null);
            SetLine(RamPageFile, null);
            return;
        }

        RamDetail.Text = $"{Formatting.Bytes(memory.Used)} / {Formatting.Bytes(memory.Total)}";
        SetLine(RamCompressed, memory.Compressed is > 0 and { } compressed
            ? $"{Formatting.Bytes(compressed)} compressed"
            : null);
        SetLine(RamCommit, memory is { CommitUsed: { } used, CommitLimit: { } limit }
            ? $"Commit {Formatting.Bytes(used)} / {Formatting.Bytes(limit)} · {Formatting.Percent(memory.CommitPercent)}"
            : null);
        SetLine(RamPageFile, memory is { PageFileUsed: { } pageUsed, PageFileTotal: > 0 and { } pageTotal }
            ? $"Page file {Formatting.Bytes(pageUsed)} / {Formatting.Bytes(pageTotal)}"
            : null);
    }

    private void UpdateBattery(BatteryReading? battery)
    {
        var visibility = battery is null ? Visibility.Collapsed : Visibility.Visible;
        BatteryRing.Visibility = BatterySection.Visibility = visibility;
        Rings.Columns = battery is null ? 3 : 4;
        if (battery is null)
        {
            return;
        }

        // A low charge only matters while the battery is draining.
        var draining = battery.State is BatteryState.Discharging or BatteryState.Unknown;
        BatteryRing.Update(battery.Percent, battery.Percent switch
        {
            <= 10 when draining => Brush("RedBrush"),
            <= 20 when draining => Brush("YellowBrush"),
            _ => Brush("GreenBrush"),
        });
        BatteryStatus.Text = BatteryMath.Status(battery);
        SetLine(BatteryDetail, BatteryMath.Detail(battery));
    }

    private static void SetLine(TextBlock line, string? text)
    {
        line.Text = text ?? string.Empty;
        line.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private Brush LoadBrush(double? percent, string baseKey) => Brush(percent switch
    {
        >= 90 => "RedBrush",
        >= 75 => "YellowBrush",
        _ => baseKey,
    });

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
