using System.Windows.Interop;
using DeskWeave.Core.AiQuota;
using DeskWeave.Core.AgentActivity;
using DeskWeave.Core.DevServers;
using DeskWeave.Core.Display;
using DeskWeave.Core.GitHubStatus;
using DeskWeave.Core.History;
using DeskWeave.Core.Insights;
using DeskWeave.Services;
using DeskWeave.Widgets;
using static DeskWeave.Interop.NativeMethods;

namespace DeskWeave.Desktop;

/// <summary>
/// One complete set of widget windows laid out on a single monitor. Data is pushed in by <see cref="WidgetHost"/>,
/// so several sets share the same sampling and polling.
/// </summary>
internal sealed class WidgetSet
{
    private const double BaseMargin = 24;
    private const double BaseGap = 12;

    private readonly SystemMonitorWidget _monitor = new();
    private readonly TopProcessesWidget _processes = new();
    private readonly GitHubStatusWidget _github = new();
    private readonly WorldClockWidget _clock = new();
    private readonly AiQuotaWidget _quota = new();
    private readonly AgentActivityWidget _agents = new();
    private readonly InsightsWidget _insights = new();
    private readonly DevServersWidget _devServers = new();
    private readonly ActivityHistoryWidget _history = new();
    private readonly DesktopWidgetWindow _monitorWindow;
    private readonly DesktopWidgetWindow _processesWindow;
    private readonly DesktopWidgetWindow _githubWindow;
    private readonly DesktopWidgetWindow _clockWindow;
    private readonly DesktopWidgetWindow _quotaWindow;
    private readonly DesktopWidgetWindow _agentsWindow;
    private readonly DesktopWidgetWindow _insightsWindow;
    private readonly DesktopWidgetWindow _devServersWindow;
    private readonly DesktopWidgetWindow _historyWindow;
    private IReadOnlySet<string> _hiddenPanels = new HashSet<string>();

    public WidgetSet(DisplayInfo display, Action layoutChanged)
    {
        Display = display;
        _monitorWindow = new DesktopWidgetWindow(_monitor, "System");
        _processesWindow = new DesktopWidgetWindow(_processes, "Top Processes");
        _githubWindow = new DesktopWidgetWindow(_github, "GitHub Status");
        _clockWindow = new DesktopWidgetWindow(_clock, "World Clock");
        _quotaWindow = new DesktopWidgetWindow(_quota, "AI Subscriptions");
        _agentsWindow = new DesktopWidgetWindow(_agents, "Agent Activity");
        _insightsWindow = new DesktopWidgetWindow(_insights, "Worth a Look");
        _devServersWindow = new DesktopWidgetWindow(_devServers, "Dev Servers");
        _historyWindow = new DesktopWidgetWindow(_history, "Last 24 Hours");

        foreach (var window in Windows)
        {
            window.SizeChanged += (_, _) => layoutChanged();
            window.DpiChanged += (_, _) => layoutChanged();
        }
    }

    public DisplayInfo Display { get; set; }

    private IEnumerable<DesktopWidgetWindow> Windows =>
        [_monitorWindow, _processesWindow, _githubWindow, _clockWindow, _quotaWindow, _agentsWindow,
            _insightsWindow, _devServersWindow, _historyWindow];

    /// <summary>Optional panels (see <see cref="Panels"/>) the user turned off. Applies at the next layout.</summary>
    public IReadOnlySet<string> HiddenPanels
    {
        get => _hiddenPanels;
        set => _hiddenPanels = value ?? throw new ArgumentNullException(nameof(value));
    }

    public void Update(SystemSample sample)
    {
        _monitor.Update(sample);
        _processes.Update(sample.Processes);
    }

    public void Update(IReadOnlyList<ProviderStatusReading> readings) => _github.Update(readings);
    public void Update(AgentActivitySnapshot snapshot) => _agents.Update(snapshot);
    public void Update(IReadOnlyList<Insight> insights, DateTimeOffset now) => _insights.Update(insights, now);
    public void Update(IReadOnlyList<DevServer> servers, DateTimeOffset now) => _devServers.Update(servers, now);
    public void Update(ActivitySnapshot snapshot) => _history.Update(snapshot);

    public void Update(
        IReadOnlyList<ProviderQuota> quotas,
        IReadOnlyDictionary<QuotaLimitKey, QuotaForecast> forecasts,
        bool refreshing,
        DateTimeOffset? updatedAt) =>
        _quota.Update(quotas, forecasts, refreshing, updatedAt);

    public void Update(IReadOnlyList<ProviderQuota> quotas, bool refreshing, DateTimeOffset? updatedAt) =>
        _quota.Update(quotas, null, refreshing, updatedAt);

    /// <summary>
    /// Lays the widgets out in DIPs of this monitor, relative to its work area, then converts to physical pixels.
    /// Positioning in pixels keeps placement exact on monitors whose DPI differs from the primary's.
    /// </summary>
    public void Layout()
    {
        var width = Display.WorkWidth;
        var height = Display.WorkHeight;
        var scale = Display.ContentScale;
        var margin = BaseMargin * scale;
        var gap = BaseGap * scale;

        _clockWindow.Scale = scale;
        _quotaWindow.Scale = scale;
        _agentsWindow.Scale = scale;
        _githubWindow.Scale = scale;
        _insightsWindow.Scale = scale;
        _devServersWindow.Scale = scale;
        _historyWindow.Scale = scale;

        // World clock: bottom center, wrapping to fit the screen width.
        _clock.SetAvailableWidth((width - 2 * margin) / scale);
        var clockSize = _clockWindow.MeasureScaled();
        var clockTop = height - margin - clockSize.Height;
        Place(_clockWindow, (width - clockSize.Width) / 2, clockTop);

        // Fit the stack without temporarily resizing either live window to the default scale.
        var availableHeight = clockTop - gap - margin;
        var stackHeight = availableHeight - gap;
        var monitorHeight = _monitorWindow.MeasureUnscaled().Height;
        var processesHeight = _processesWindow.MeasureUnscaled().Height;
        var showProcessesBelowMonitor = processesHeight * scale < stackHeight;
        var monitorScale = scale;
        var processesScale = scale;
        if (showProcessesBelowMonitor)
        {
            monitorScale = processesScale = Math.Min(scale, stackHeight / (monitorHeight + processesHeight));
        }
        else if (availableHeight > 0 && monitorHeight * scale > availableHeight)
        {
            // Read-only widgets cannot scroll. Fit all adapters above the clock instead of clipping.
            monitorScale = availableHeight / monitorHeight;
        }
        _monitorWindow.Scale = monitorScale;
        _processesWindow.Scale = processesScale;
        var monitorSize = _monitorWindow.MeasureScaled();
        var monitorLeft = width - margin - monitorSize.Width;
        var monitorBottom = margin + monitorSize.Height;
        Place(_monitorWindow, monitorLeft, margin);

        var processesBottom = monitorBottom;
        if (showProcessesBelowMonitor)
        {
            var processesSize = _processesWindow.MeasureScaled();
            var processesTop = monitorBottom + gap;
            Place(_processesWindow, width - margin - processesSize.Width, processesTop);
            processesBottom = processesTop + processesSize.Height;
        }
        else
        {
            _processesWindow.Hide();
        }

        // AI subscriptions: top left, hidden when there are no paid plans or it does not fit above the clock.
        var limit = clockTop - gap;
        var leftBound = margin;
        var quotaSize = _quotaWindow.MeasureScaled();
        var quotaBottom = margin;

        // Left columns from the screen edge inward; the optional panels fill them afterwards.
        var columns = new List<Column>();
        if (_quota.HasProviders && margin + quotaSize.Height <= limit && margin + quotaSize.Width + gap <= monitorLeft)
        {
            Place(_quotaWindow, margin, margin);
            leftBound += quotaSize.Width + gap;
            quotaBottom += quotaSize.Height + gap;
            columns.Add(new Column(margin, quotaSize.Width, quotaBottom));
        }
        else
        {
            _quotaWindow.Hide();
        }

        // Agent attention shares the left column, never covering subscriptions or the clock.
        var agentsSize = _agentsWindow.MeasureScaled();
        if (_agents.HasSources && quotaBottom + agentsSize.Height <= limit
            && margin + agentsSize.Width + gap <= monitorLeft)
        {
            Place(_agentsWindow, margin, quotaBottom);
            leftBound = Math.Max(leftBound, margin + agentsSize.Width + gap);
            if (columns.Count == 0)
            {
                columns.Add(new Column(margin, agentsSize.Width, quotaBottom + agentsSize.Height + gap));
            }
            else
            {
                columns[0].Fill(agentsSize.Width, quotaBottom + agentsSize.Height + gap);
            }
        }
        else if (_agents.HasSources && margin + agentsSize.Height <= limit
                 && leftBound + agentsSize.Width + gap <= monitorLeft)
        {
            Place(_agentsWindow, leftBound, margin);
            columns.Add(new Column(leftBound, agentsSize.Width, margin + agentsSize.Height + gap));
            leftBound += agentsSize.Width + gap;
        }
        else
        {
            _agentsWindow.Hide();
        }

        // GitHub status: below both right-side panels when tall enough, beside them on short wide screens.
        var githubSize = _githubWindow.MeasureScaled();
        var rightBound = monitorLeft;
        if (processesBottom + gap + githubSize.Height <= limit)
        {
            Place(_githubWindow, width - margin - githubSize.Width, processesBottom + gap);
        }
        else if (margin + githubSize.Height <= limit && monitorLeft - gap - githubSize.Width >= leftBound)
        {
            rightBound = monitorLeft - gap - githubSize.Width;
            Place(_githubWindow, rightBound, margin);
        }
        else
        {
            _githubWindow.Hide();
        }

        // Optional panels, in priority order: each takes the first left column with room, never reaching the
        // right-side panels or the clock.
        PlaceInColumn(_insightsWindow, !_hiddenPanels.Contains(Panels.Insights), columns, margin, gap, rightBound, limit);
        PlaceInColumn(_devServersWindow, !_hiddenPanels.Contains(Panels.DevServers) && _devServers.HasServers,
            columns, margin, gap, rightBound, limit);
        PlaceInColumn(_historyWindow, !_hiddenPanels.Contains(Panels.ActivityHistory) && _history.HasData,
            columns, margin, gap, rightBound, limit);
    }

    /// <summary>
    /// Places a panel at the top of the first column with room below its last panel, or in a new column after the last
    /// one. The panel must end a gap before the next column (or the right-side panels) and above the clock.
    /// </summary>
    private void PlaceInColumn(
        DesktopWidgetWindow window, bool wanted, List<Column> columns, double margin, double gap, double rightBound,
        double limit)
    {
        if (wanted)
        {
            var size = window.MeasureScaled();
            for (var index = 0; index <= columns.Count; index++)
            {
                var existing = index < columns.Count ? columns[index] : null;
                var left = existing?.Left ?? (columns.Count == 0 ? margin : columns[^1].Left + columns[^1].Width + gap);
                var top = existing?.Top ?? margin;
                var right = index + 1 < columns.Count ? columns[index + 1].Left : rightBound;
                if (left + size.Width + gap > right || top + size.Height > limit)
                {
                    continue;
                }

                Place(window, left, top);
                if (existing is null)
                {
                    columns.Add(new Column(left, size.Width, top + size.Height + gap));
                }
                else
                {
                    existing.Fill(size.Width, top + size.Height + gap);
                }

                return;
            }
        }

        window.Hide();
    }

    /// <summary>A left-side column: its left edge, its widest panel and the next free top.</summary>
    private sealed class Column(double left, double width, double top)
    {
        public double Left { get; } = left;
        public double Width { get; private set; } = width;
        public double Top { get; private set; } = top;

        public void Fill(double width, double top)
        {
            Width = Math.Max(Width, width);
            Top = top;
        }
    }

    public void Hide()
    {
        foreach (var window in Windows)
        {
            window.Hide();
        }
    }

    public void Close()
    {
        foreach (var window in Windows)
        {
            window.Close();
        }
    }

    private void Place(DesktopWidgetWindow window, double left, double top)
    {
        var (x, y) = Display.ToPixels(left, top);
        var handle = new WindowInteropHelper(window).EnsureHandle();
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        if (!window.IsVisible)
        {
            window.Show();

            // Showing can resize the window for its first DPI; pin the position again.
            SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }
}
