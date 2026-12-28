using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskWeave.Core;
using DeskWeave.Core.Insights;

namespace DeskWeave.Widgets;

/// <summary>Short list of conditions that have lasted long enough to deserve attention.</summary>
public partial class InsightsWidget : UserControl
{
    public const int MaximumVisibleItems = 4;
    private InsightRow[] _rows = [];

    public InsightsWidget()
    {
        InitializeComponent();
        Update([], DateTimeOffset.UtcNow);
    }

    public void Update(IReadOnlyList<Insight> insights, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(insights);
        var active = insights.Count(insight => !insight.Resolved);
        Summary.Text = active == 0 ? string.Empty : active == 1 ? "1 item" : $"{active} items";
        Summary.Foreground = Brush(insights.Any(insight => !insight.Resolved && insight.Severity == InsightSeverity.Critical)
            ? "RedBrush"
            : active > 0 ? "YellowBrush" : "MutedBrush");

        // Severity is spelled out for critical items so it does not rely on the dot color alone.
        var rows = insights.Take(MaximumVisibleItems).Select(insight => new InsightRow(
            insight.Title,
            insight.Detail,
            insight.ResolvedAt is { } resolved
                ? $"Resolved {Formatting.Duration(now - resolved)} ago"
                : (insight.Severity == InsightSeverity.Critical ? "Critical · " : string.Empty)
                  + $"For {Formatting.Duration(now - insight.Since)}",
            Brush(insight.Resolved ? "GreenBrush" : insight.Severity switch
            {
                InsightSeverity.Critical => "RedBrush",
                InsightSeverity.Warning => "YellowBrush",
                _ => "AccentBrush",
            }),
            Brush(insight.Resolved ? "MutedBrush" : "ForegroundBrush"))).ToArray();
        if (!_rows.SequenceEqual(rows))
        {
            _rows = rows;
            Items.ItemsSource = rows;
        }

        EmptyState.Visibility = insights.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var overflow = insights.Count - MaximumVisibleItems;
        Overflow.Text = overflow > 0 ? $"+{overflow} more" : string.Empty;
        Overflow.Visibility = overflow > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed record InsightRow(string Title, string Detail, string Timing, Brush Tint, Brush TitleBrush);

    private Brush Brush(string key) => (Brush)FindResource(key);
}
