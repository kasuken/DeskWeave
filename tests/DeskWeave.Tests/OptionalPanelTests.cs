using System.Windows;
using System.Windows.Threading;
using DeskWeave.Core.DevServers;
using DeskWeave.Core.History;
using DeskWeave.Core.Insights;
using DeskWeave.Widgets;

namespace DeskWeave.Tests;

[Collection("WPF")]
public class OptionalPanelTests(WpfFixture fixture)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Insights_ShowsSeverityTimingAndOverflow()
    {
        fixture.Run(() =>
        {
            var widget = new InsightsWidget();
            Assert.Equal(Visibility.Visible, widget.EmptyState.Visibility);
            Assert.Equal(string.Empty, widget.Summary.Text);

            widget.Update(
            [
                new("disk", InsightSeverity.Critical, "C:\\ is almost full", "900 MB free", Now.AddMinutes(-12)),
                new("cpu", InsightSeverity.Warning, "node keeps a core busy", "Avg 12% CPU", Now.AddMinutes(-15)),
                new("idle", InsightSeverity.Info, "web has been idle", ":5173", Now.AddHours(-2)),
                new("ram", InsightSeverity.Warning, "Memory is running low", "92% in use", Now.AddMinutes(-40), Now.AddMinutes(-3)),
                new("hot", InsightSeverity.Warning, "CPU is running hot", "91 °C", Now.AddMinutes(-50), Now.AddMinutes(-5)),
            ], Now);

            var rows = widget.Items.Items.Cast<InsightsWidget.InsightRow>().ToArray();
            Assert.Equal(["Critical · For 12m", "For 15m", "For 2h 0m", "Resolved 3m ago"], rows.Select(row => row.Timing));
            Assert.Same(Application.Current.FindResource("MutedBrush"), rows[3].TitleBrush);
            Assert.Same(Application.Current.FindResource("RedBrush"), rows[0].Tint);
            Assert.Same(Application.Current.FindResource("GreenBrush"), rows[3].Tint);
            Assert.Equal("3 items", widget.Summary.Text);
            Assert.Same(Application.Current.FindResource("RedBrush"), widget.Summary.Foreground);
            Assert.Equal("+1 more", widget.Overflow.Text);
            Assert.Equal(Visibility.Collapsed, widget.EmptyState.Visibility);
        });
    }

    [Fact]
    public void DevServers_SummarizesPortsRuntimeAndIdleState()
    {
        fixture.Run(() =>
        {
            var widget = new DevServersWidget();
            Assert.False(widget.HasServers);

            widget.Update(
            [
                new(10, "web", "node", [5173], false, Now.AddMinutes(-90), TimeSpan.FromMinutes(1), false),
                new(11, "api", ".NET", [5000, 5001, 7001], true, null, TimeSpan.Zero, false),
                new(12, "docs", "hugo", [1313], false, Now.AddHours(-5), TimeSpan.FromHours(2), true),
            ], Now);

            Assert.True(widget.HasServers);
            Assert.Equal("2 running · 1 idle", widget.Summary.Text);
            Assert.Equal(
                [
                    ("web", ":5173", "node · up 1h 30m", Visibility.Collapsed),
                    ("api", ":5000 +2", ".NET · running", Visibility.Visible),
                    ("docs", ":1313", "hugo · idle 2h 0m", Visibility.Collapsed),
                ],
                widget.Servers.Items.Cast<DevServersWidget.ServerRow>()
                    .Select(row => (row.Project, row.Ports, row.Detail, row.LanVisibility)));

            widget.Update([], Now);
            Assert.False(widget.HasServers);
            Assert.Empty(widget.Servers.Items);
        });
    }

    [Fact]
    public void ActivityHistory_ColorsHoursByTheBusiestAppsOfTheDay()
    {
        fixture.Run(() =>
        {
            var widget = new ActivityHistoryWidget();
            var window = OffscreenWindow(widget);
            try
            {
                window.Show();
                var start = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.FromHours(1));
                var hours = Enumerable.Range(0, 24).Select(hour => new HourSlot(start.AddHours(hour), null)).ToArray();
                hours[19] = hours[19] with { Activity = new HourActivity(3, 5, []) };
                hours[20] = hours[20] with { Activity = new HourActivity(40, 80, [new("Code", 900), new("chrome", 300)]) };
                hours[21] = hours[21] with { Activity = new HourActivity(10, 30, [new("chrome", 500)]) };
                hours[22] = hours[22] with { Activity = new HourActivity(5, 10, [new("dotnet", 200)]) };
                hours[23] = hours[23] with { Activity = new HourActivity(60, 95, [new("ffmpeg", 100)]) };

                widget.Update(new ActivitySnapshot(hours));
                FlushLayout();

                Assert.True(widget.HasData);
                Assert.Equal(["Code", "chrome", "dotnet"], widget.LegendEntries.Select(entry => entry.Name));
                Assert.Equal("AccentBrush", widget.BrushKey("code"));
                Assert.Equal("BlueBrush", widget.BrushKey("ffmpeg"));
                Assert.Equal("MutedBrush", widget.BrushKey(null));
                Assert.Equal("Busiest 23:00 · 60% avg", widget.Busiest.Text);
                Assert.Equal(4, widget.Legend.Children.Count);
                Assert.Equal(24, widget.Bars.Children.Count);

                widget.Update(ActivitySnapshot.Empty);
                Assert.False(widget.HasData);
                Assert.Empty(widget.Bars.Children);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static Window OffscreenWindow(FrameworkElement content) => new()
    {
        Content = content, SizeToContent = SizeToContent.WidthAndHeight,
        Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false,
    };

    private static void FlushLayout() =>
        Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
