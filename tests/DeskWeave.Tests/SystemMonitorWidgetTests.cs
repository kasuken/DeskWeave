using System.Windows;
using System.Windows.Threading;
using DeskWeave.Core;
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

    private static void AssertRow(FanRow row, string name, string rpm, bool animated)
    {
        Assert.Equal(name, row.FanName.Text);
        Assert.Equal(rpm, row.Speed.Text);
        Assert.Equal(animated, row.Rotation.HasAnimatedProperties);
    }

    private static void FlushLayout() =>
        Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
}
