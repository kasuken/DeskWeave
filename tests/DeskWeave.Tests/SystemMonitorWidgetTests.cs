using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskWeave.Core;
using DeskWeave.Core.History;
using DeskWeave.Core.Power;
using DeskWeave.Services;
using DeskWeave.Widgets;

namespace DeskWeave.Tests;

[Collection("WPF")]
public class SystemMonitorWidgetTests(WpfFixture fixture)
{
    [Fact]
    public void Update_FansFollowLiveReadingsWithoutDuplicateCardsOrStaleMotion()
    {
        fixture.Run(() =>
        {
            var widget = new SystemMonitorWidget();
            var window = new Window
            {
                Content = widget, SizeToContent = SizeToContent.WidthAndHeight,
                Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
            };
            try
            {
                widget.Resources[SystemParameters.ClientAreaAnimationKey] = true;
                window.Show();
                var adapter = new AcceleratorSample("Graphics fan", "GPU", new(0, 1),
                    null, new Dictionary<string, double>(), null, null, null, null, null);
                var sample = new SystemSample(null, 4, null, null, null, null,
                    new(false, "", "", "", "", null, null), [adapter]);
                widget.Update(sample);
                FlushLayout();
                Assert.Equal(Visibility.Collapsed, widget.FanSection.Visibility);

                widget.Update(sample with
                {
                    SystemFans = [new("CPU fan", 1200)],
                    Accelerators = [adapter with { FanRpm = 0 }],
                });
                FlushLayout();
                Assert.True(widget.FanSection.IsVisible);
                Assert.Empty(widget.Accelerators.Items);
                var running = (FanRow)widget.FanRows.Children[0];
                var stopped = (FanRow)widget.FanRows.Children[1];
                AssertRow(running, "CPU fan", "1200 RPM", true);
                AssertRow(stopped, "Graphics fan", "0 RPM", false);

                widget.Update(sample with { SystemFans = [new("CPU fan", 1250)] });
                FlushLayout();
                Assert.Same(running, Assert.Single(widget.FanRows.Children));
                AssertRow(running, "CPU fan", "1250 RPM", true);
                widget.Resources[SystemParameters.ClientAreaAnimationKey] = false;
                FlushLayout();
                AssertRow(running, "CPU fan", "1250 RPM", false);
                widget.Resources[SystemParameters.ClientAreaAnimationKey] = true;
                FlushLayout();
                AssertRow(running, "CPU fan", "1250 RPM", true);

                window.Hide();
                Assert.False(running.Rotation.HasAnimatedProperties);
                window.Show();
                widget.Update(sample with { SystemFans = [new("CPU fan", 0)] });
                FlushLayout();
                AssertRow(running, "CPU fan", "0 RPM", false);
                widget.Update(sample with { Accelerators = [adapter with { FanRpm = 900 }] });
                AssertRow(running, "Graphics fan", "900 RPM", true);
                widget.Update(sample);
                FlushLayout();
                Assert.Equal(Visibility.Collapsed, widget.FanSection.Visibility);
                Assert.False(running.Rotation.HasAnimatedProperties);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Update_ShowsMemoryDetailBatteryAndTodaysNetworkOnlyWhenKnown()
    {
        fixture.Run(() =>
        {
            var widget = new SystemMonitorWidget();
            var memory = new MemorySample(8L << 30, 16L << 30, 50)
            {
                CommitUsed = 10L << 30, CommitLimit = 20L << 30, Compressed = 512L << 20,
                PageFileUsed = 1L << 30, PageFileTotal = 4L << 30,
            };
            var sample = new SystemSample(25, 8, memory, null, null, null, new(false, "", "", "", "", null, null), []);

            widget.Update(sample);
            Assert.Equal("25%", widget.CpuRing.Text);
            Assert.Equal("8.0 GB / 16.0 GB", widget.RamDetail.Text);
            Assert.Equal("512 MB compressed", widget.RamCompressed.Text);
            Assert.Equal("Commit 10.0 GB / 20.0 GB · 50%", widget.RamCommit.Text);
            Assert.Equal("Page file 1.0 GB / 4.0 GB", widget.RamPageFile.Text);
            Assert.Equal(Visibility.Collapsed, widget.BatterySection.Visibility);
            Assert.Equal(Visibility.Collapsed, widget.BatteryRing.Visibility);
            Assert.Equal(3, widget.Rings.Columns);
            Assert.Equal(Visibility.Collapsed, widget.NetToday.Visibility);

            widget.Update(sample with
            {
                Memory = new MemorySample(8L << 30, 16L << 30, 50),
                Battery = new BatteryReading(8, BatteryState.Discharging, TimeSpan.FromMinutes(25), 9.5, 81, 300),
                NetworkToday = new NetworkUsageDay(new DateOnly(2026, 12, 28), 3L << 30, 512L << 20),
            });
            Assert.Equal("8.0 GB / 16.0 GB", widget.RamDetail.Text);
            Assert.Equal(Visibility.Collapsed, widget.RamCompressed.Visibility);
            Assert.Equal(Visibility.Collapsed, widget.RamCommit.Visibility);
            Assert.Equal(Visibility.Collapsed, widget.RamPageFile.Visibility);
            Assert.Equal(Visibility.Visible, widget.BatterySection.Visibility);
            Assert.Equal(4, widget.Rings.Columns);
            Assert.Equal("On battery · 25m left", widget.BatteryStatus.Text);
            Assert.Equal("9.5 W · Health 81% · 300 cycles", widget.BatteryDetail.Text);
            Assert.Same(Application.Current.FindResource("RedBrush"), widget.BatteryRing.Arc.Stroke);
            Assert.Equal("Today ↓ 3.0 GB  ↑ 512 MB", widget.NetToday.Text);

            widget.Update(sample with { Battery = new BatteryReading(8, BatteryState.Charging, null, null, null, null) });
            Assert.Same(Application.Current.FindResource("GreenBrush"), widget.BatteryRing.Arc.Stroke);
            Assert.Equal(Visibility.Collapsed, widget.BatteryDetail.Visibility);
        });
    }

    [Fact]
    public void RingGauge_ArcRunsClockwiseFromTheTop()
    {
        fixture.Run(() =>
        {
            Assert.Null(RingGauge.ArcGeometry(null));
            Assert.Null(RingGauge.ArcGeometry(0));
            Assert.IsType<EllipseGeometry>(RingGauge.ArcGeometry(100));

            // Half a turn from 12 o'clock to 6 o'clock covers only the right half of the ring.
            var half = RingGauge.ArcGeometry(50)!.Bounds;
            Assert.Equal(28, half.Left, 3);
            Assert.Equal(53.5, half.Right, 3);
            Assert.Equal(2.5, half.Top, 3);
            Assert.Equal(53.5, half.Bottom, 3);
        });
    }

    private static void AssertRow(FanRow row, string name, string rpm, bool animated)
    {
        Assert.Equal(name, row.FanName.Text);
        Assert.Equal(rpm, row.Speed.Text);
        Assert.Equal(animated, row.Rotation.HasAnimatedProperties);
    }

    private static void FlushLayout() =>
        Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
