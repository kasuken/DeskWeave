using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;
using DeskWeave.Core.DevServers;

namespace DeskWeave.Widgets;

/// <summary>Local development servers that are listening for connections, with how long each has been idle.</summary>
public partial class DevServersWidget : UserControl
{
    public const int MaximumVisibleServers = 6;
    private ServerRow[] _rows = [];

    public DevServersWidget()
    {
        InitializeComponent();
        Update([], DateTimeOffset.UtcNow);
    }

    public bool HasServers { get; private set; }

    public void Update(IReadOnlyList<DevServer> servers, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(servers);
        HasServers = servers.Count > 0;
        var idle = servers.Count(server => server.Idle);
        Summary.Text = idle == 0 ? $"{servers.Count} running" : $"{servers.Count - idle} running · {idle} idle";

        var rows = servers.Take(MaximumVisibleServers).Select(server => new ServerRow(
            server.Project,
            server.Ports.Count <= 2 ? string.Join(" ", server.Ports.Select(port => ":" + port)) : $":{server.Ports[0]} +{server.Ports.Count - 1}",
            $"{server.Runtime} · {Timing(server, now)}",
            server.Exposed ? Visibility.Visible : Visibility.Collapsed,
            Brush(server.Idle ? "MutedBrush" : "ForegroundBrush"),
            Brush(server.Idle ? "MutedBrush" : "AccentBrush"))).ToArray();
        if (!_rows.SequenceEqual(rows))
        {
            _rows = rows;
            Servers.ItemsSource = rows;
        }

        var overflow = servers.Count - MaximumVisibleServers;
        Overflow.Text = overflow > 0 ? $"+{overflow} more" : string.Empty;
        Overflow.Visibility = overflow > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed record ServerRow(
        string Project, string Ports, string Detail, Visibility LanVisibility, Brush ProjectBrush, Brush PortsBrush);

    private Brush Brush(string key) => (Brush)FindResource(key);

    private static string Timing(DevServer server, DateTimeOffset now)
    {
        if (server.Idle)
        {
            return $"idle {Formatting.Duration(server.IdleFor)}";
        }

        return server.StartedAt is { } started ? $"up {Formatting.Duration(now - started)}" : "running";
    }
}
