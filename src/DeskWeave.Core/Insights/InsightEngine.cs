using System.Globalization;
using DeskWeave.Core.AiQuota;

namespace DeskWeave.Core.Insights;

public enum InsightSeverity
{
    Info,
    Warning,
    Critical,
}

/// <summary>Something worth a look. <see cref="Since"/> is when the condition started; resolved insights stay briefly.</summary>
public sealed record Insight(
    string Key,
    InsightSeverity Severity,
    string Title,
    string Detail,
    DateTimeOffset Since,
    DateTimeOffset? ResolvedAt = null)
{
    public bool Resolved => ResolvedAt is not null;
}

public sealed record ProcessReading(int ProcessId, string Name, double? CpuPercent, long? WorkingSet);

/// <summary>One machine sample. Percentages are 0-100; process CPU is a share of total logical-processor capacity.</summary>
public sealed record MachineReading(
    DateTimeOffset At,
    int LogicalProcessors,
    double? MemoryPercent,
    double? CommitPercent,
    IReadOnlyList<DriveSpace> Drives,
    double? CpuTemperature,
    double? BatteryPercent,
    bool OnBattery,
    TimeSpan? BatteryRemaining,
    IReadOnlyList<ProcessReading> Processes);

/// <summary>Free and total bytes of one drive, such as "D:". <see cref="IsSystem"/> marks the Windows drive.</summary>
public sealed record DriveSpace(string Name, long Free, long Total, bool IsSystem);

public sealed record IdleServer(string Project, IReadOnlyList<int> Ports, TimeSpan IdleFor);

/// <summary>
/// Turns live readings into a short list of conditions that have lasted long enough to matter, such as an app keeping a
/// CPU busy, memory that keeps growing, a nearly full drive or an AI limit about to run out. Not thread-safe.
/// </summary>
public sealed class InsightEngine
{
    /// <summary>A condition may lapse this long (a brief dip) without restarting its timer.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan ResolvedRetention = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan CpuBusyAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MemoryHighAfter = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan HotAfter = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MemoryGrowthWindow = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MemoryGrowthMinimumSpan = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan DevServerIdleAfter = TimeSpan.FromHours(1);

    /// <summary>Busy means at least this share of one logical processor.</summary>
    public const double CpuBusyCoreShare = 0.9;
    public const long MemoryGrowthBytes = 512L * 1024 * 1024;
    public const double MemoryGrowthRatio = 1.25;
    public const double MemoryHighPercent = 90;
    public const double MemoryCriticalPercent = 95;
    public const double CommitHighPercent = 90;
    public const double DiskLowPercent = 10;
    public const long DiskLowBytes = 5L * 1024 * 1024 * 1024;
    public const double DiskCriticalPercent = 3;
    public const long DiskCriticalBytes = 1L * 1024 * 1024 * 1024;
    public const long DataDiskLowBytes = 20L * 1024 * 1024 * 1024;
    public const long DataDiskCriticalBytes = 5L * 1024 * 1024 * 1024;
    public const double HotCelsius = 90;
    public const double BatteryLowPercent = 20;
    public const double BatteryCriticalPercent = 10;
    public const double QuotaHighPercent = 90;

    private const string IdleServersKey = "dev-servers:idle";

    private readonly Dictionary<string, Condition> _conditions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Insight> _resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<(int ProcessId, string Name), List<(DateTimeOffset At, long Bytes)>> _memory = [];
    private IReadOnlyList<ProviderQuota> _quotas = [];
    private IReadOnlyDictionary<QuotaLimitKey, QuotaForecast> _forecasts = new Dictionary<QuotaLimitKey, QuotaForecast>();
    private IReadOnlyList<IdleServer> _idleServers = [];

    public void SetQuotas(IReadOnlyList<ProviderQuota> quotas, IReadOnlyDictionary<QuotaLimitKey, QuotaForecast>? forecasts)
    {
        _quotas = quotas ?? throw new ArgumentNullException(nameof(quotas));
        _forecasts = forecasts ?? new Dictionary<QuotaLimitKey, QuotaForecast>();
    }

    public void SetIdleServers(IReadOnlyList<IdleServer> servers) =>
        _idleServers = servers ?? throw new ArgumentNullException(nameof(servers));

    /// <summary>Stops watching dev servers without reporting an idle server as resolved, e.g. when its panel is hidden.</summary>
    public void ClearIdleServers()
    {
        _idleServers = [];
        Forget(IdleServersKey);
    }

    public void Observe(MachineReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var now = reading.At;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        ObserveProcesses(reading, seen);
        ObserveMachine(reading, seen);
        ObserveQuotas(now, seen);
        ObserveIdleServers(now, seen);

        foreach (var (key, condition) in _conditions.ToArray())
        {
            if (seen.Contains(key) || now - condition.LastSeen <= Grace)
            {
                continue;
            }

            _conditions.Remove(key);
            if (condition.IsActive)
            {
                _resolved[key] = condition.ToInsight(key) with { ResolvedAt = condition.LastSeen };
            }
        }

        foreach (var (key, insight) in _resolved.ToArray())
        {
            if (now - insight.ResolvedAt!.Value > ResolvedRetention || (_conditions.TryGetValue(key, out var again) && again.IsActive))
            {
                _resolved.Remove(key);
            }
        }
    }

    /// <summary>Active insights by severity then age, followed by recently resolved ones, newest first.</summary>
    public IReadOnlyList<Insight> Current() =>
        _conditions.Where(pair => pair.Value.IsActive)
            .Select(pair => pair.Value.ToInsight(pair.Key))
            .OrderByDescending(insight => insight.Severity)
            .ThenBy(insight => insight.Since)
            .ThenBy(insight => insight.Key, StringComparer.Ordinal)
            .Concat(_resolved.Values.OrderByDescending(insight => insight.ResolvedAt).ThenBy(insight => insight.Key, StringComparer.Ordinal))
            .ToArray();

    private void ObserveProcesses(MachineReading reading, HashSet<string> seen)
    {
        var now = reading.At;
        var coreShare = 100.0 / Math.Max(1, reading.LogicalProcessors);
        var live = new HashSet<(int, string)>();
        foreach (var process in reading.Processes)
        {
            if (process.ProcessId == 0 || string.IsNullOrWhiteSpace(process.Name))
            {
                continue;
            }

            var identity = (process.ProcessId, process.Name);
            live.Add(identity);
            if (process.CpuPercent is { } cpu && cpu >= coreShare * CpuBusyCoreShare)
            {
                var condition = Touch(seen, $"cpu:{process.ProcessId}:{process.Name}", now, CpuBusyAfter, cpu);
                var average = condition.Average;
                condition.Set(InsightSeverity.Warning, $"{process.Name} is keeping the CPU busy",
                    $"Avg {Number(average)}% CPU · ≈{(average / coreShare).ToString("0.0", CultureInfo.InvariantCulture)} cores");
            }

            if (process.WorkingSet is { } bytes)
            {
                ObserveMemoryGrowth(identity, process.Name, bytes, now, seen);
            }
        }

        foreach (var key in _memory.Keys.Where(key => !live.Contains(key)).ToArray())
        {
            _memory.Remove(key);
        }
    }

    private void ObserveMemoryGrowth((int ProcessId, string Name) identity, string name, long bytes, DateTimeOffset now,
        HashSet<string> seen)
    {
        if (!_memory.TryGetValue(identity, out var series))
        {
            _memory[identity] = series = [];
        }

        if (series.Count == 0 || now - series[^1].At >= TimeSpan.FromMinutes(1) || now < series[^1].At)
        {
            series.Add((now, bytes));
            series.RemoveAll(point => now - point.At > MemoryGrowthWindow || point.At > now);
        }

        if (series.Count < 2 || series[^1].At - series[0].At < MemoryGrowthMinimumSpan)
        {
            return;
        }

        var first = series[0].Bytes;
        var last = series[^1].Bytes;
        var growth = last - first;
        var increasing = 0;
        for (var index = 1; index < series.Count; index++)
        {
            if (series[index].Bytes > series[index - 1].Bytes) increasing++;
        }

        if (growth >= MemoryGrowthBytes && last >= first * MemoryGrowthRatio
            && increasing >= 0.75 * (series.Count - 1) && last >= 0.95 * series.Max(point => point.Bytes))
        {
            var condition = Touch(seen, $"memory:{identity.ProcessId}:{name}", now, TimeSpan.Zero);
            condition.Set(InsightSeverity.Warning, $"{name} memory keeps growing",
                $"+{Formatting.Bytes(growth)} in {Formatting.Duration(series[^1].At - series[0].At)} · now {Formatting.Bytes(last)}");
        }
    }

    private void ObserveMachine(MachineReading reading, HashSet<string> seen)
    {
        var now = reading.At;
        if (reading.MemoryPercent is { } memory && memory >= MemoryHighPercent)
        {
            var largest = reading.Processes.Where(p => p.WorkingSet is > 0 && p.ProcessId != 0)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => (Name: group.Key, Bytes: group.Sum(p => p.WorkingSet!.Value)))
                .OrderByDescending(app => app.Bytes).FirstOrDefault();
            Touch(seen, "ram", now, MemoryHighAfter).Set(
                memory >= MemoryCriticalPercent ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"Memory is {Number(memory)}% full",
                largest.Name is null ? "Close apps you are not using" : $"Largest: {largest.Name} {Formatting.Bytes(largest.Bytes)}");
        }

        if (reading.CommitPercent is { } commit && commit >= CommitHighPercent)
        {
            Touch(seen, "commit", now, MemoryHighAfter).Set(InsightSeverity.Warning,
                "Committed memory is near the limit",
                $"{Number(commit)}% of the commit limit · apps may fail to allocate memory");
        }

        ObserveDrives(reading, seen);

        if (reading.CpuTemperature is { } celsius && celsius >= HotCelsius)
        {
            Touch(seen, "temperature", now, HotAfter).Set(InsightSeverity.Warning, "CPU is running hot",
                $"{Formatting.Temperature(celsius)} at the hottest thermal zone");
        }

        if (reading.OnBattery && reading.BatteryPercent is { } battery && battery <= BatteryLowPercent)
        {
            Touch(seen, "battery", now, TimeSpan.Zero).Set(
                battery <= BatteryCriticalPercent ? InsightSeverity.Critical : InsightSeverity.Warning,
                $"Battery at {Number(battery)}%",
                reading.BatteryRemaining is { } left ? $"About {Formatting.Duration(left)} left · plug in soon" : "Plug in soon");
        }
    }

    private void ObserveDrives(MachineReading reading, HashSet<string> seen)
    {
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var drive in reading.Drives)
        {
            if (drive.Total <= 0 || drive.Free < 0)
            {
                continue;
            }

            var name = string.IsNullOrEmpty(drive.Name) ? "System drive" : drive.Name;
            var key = $"disk:{name}";
            listed.Add(key);

            // Windows needs gigabytes free on its own drive for updates and paging, so either limit counts there.
            // Another drive must be low on both, so a small drive is not flagged for a few gigabytes and a large
            // archive drive kept nearly full on purpose does not hold a slot forever.
            var percent = 100.0 * drive.Free / drive.Total;
            var (low, critical) = drive.IsSystem
                ? (percent < DiskLowPercent || drive.Free < DiskLowBytes,
                    percent < DiskCriticalPercent || drive.Free < DiskCriticalBytes)
                : (percent < DiskLowPercent && drive.Free < DataDiskLowBytes,
                    percent < DiskCriticalPercent && drive.Free < DataDiskCriticalBytes);
            if (low)
            {
                Touch(seen, key, reading.At, TimeSpan.Zero).Set(
                    critical ? InsightSeverity.Critical : InsightSeverity.Warning,
                    $"{name} is almost full",
                    $"{Formatting.Bytes(drive.Free)} free ({Number(percent)}%)");
            }
        }

        // An unplugged or locked drive has not been freed, so its item is dropped rather than shown as resolved.
        foreach (var key in _conditions.Keys.Concat(_resolved.Keys)
                     .Where(key => key.StartsWith("disk:", StringComparison.Ordinal) && !listed.Contains(key)).ToArray())
        {
            Forget(key);
        }
    }

    private void ObserveQuotas(DateTimeOffset now, HashSet<string> seen)
    {
        foreach (var quota in _quotas)
        {
            foreach (var limit in quota.Limits)
            {
                var key = $"quota:{quota.Id}:{limit.Identity ?? limit.Label}";
                if (limit.Unlimited || limit.UsedPercent is not { } used || !double.IsFinite(used))
                {
                    continue;
                }

                var forecast = limit.Identity is { } identity
                               && _forecasts.TryGetValue(new QuotaLimitKey(quota.Id, quota.Plan, identity), out var known)
                    ? QuotaForecastEngine.AtTime(quota, limit, known, now)
                    : QuotaForecastEngine.AtTime(quota, limit, new QuotaForecast(QuotaForecastKind.Collecting, string.Empty), now);

                // Old or offline readings say nothing about the limit now, so they neither raise nor resolve an item.
                if (forecast.Kind == QuotaForecastKind.Stale)
                {
                    Forget(key);
                    continue;
                }

                // The limit has reset; the item resolves until a refreshed reading arrives.
                if (forecast.Kind == QuotaForecastKind.ResetDue)
                {
                    continue;
                }

                var resets = limit.ResetsAt is { } at && at > now ? $"Resets in {Formatting.Duration(at - now)}" : "Waiting for reset";
                var label = $"{quota.Name} {limit.Label}";
                if (forecast.Kind == QuotaForecastKind.Exhausted)
                {
                    Touch(seen, key, now, TimeSpan.Zero).Set(InsightSeverity.Critical, $"{label} limit reached", resets);
                }
                else if (forecast.Kind == QuotaForecastKind.Estimate && forecast.TimeToExhaustion is not null)
                {
                    Touch(seen, key, now, TimeSpan.Zero).Set(InsightSeverity.Warning, $"{label} may run out before reset",
                        forecast.Message);
                }
                else if (used >= QuotaHighPercent)
                {
                    Touch(seen, key, now, TimeSpan.Zero).Set(InsightSeverity.Warning, $"{label} is {Number(used)}% used", resets);
                }
            }
        }
    }

    private void ObserveIdleServers(DateTimeOffset now, HashSet<string> seen)
    {
        var idle = _idleServers.Where(server => server.IdleFor >= DevServerIdleAfter && server.Ports.Count > 0)
            .OrderByDescending(server => server.IdleFor).ToArray();
        if (idle.Length == 0)
        {
            return;
        }

        var title = idle.Length == 1
            ? $"{idle[0].Project} idle for {Formatting.Duration(idle[0].IdleFor)}"
            : $"{idle.Length} dev servers idle for over an hour";
        var detail = string.Join(", ", idle.Take(3).Select(server =>
            $"{server.Project} :{server.Ports[0].ToString(CultureInfo.InvariantCulture)}"));
        if (idle.Length > 3)
        {
            detail += $" +{idle.Length - 3} more";
        }

        Touch(seen, IdleServersKey, now, TimeSpan.Zero).Set(InsightSeverity.Info, title, detail);
    }

    private void Forget(string key)
    {
        _conditions.Remove(key);
        _resolved.Remove(key);
    }

    private Condition Touch(HashSet<string> seen, string key, DateTimeOffset now, TimeSpan minimum, double? metric = null)
    {
        seen.Add(key);
        if (!_conditions.TryGetValue(key, out var condition) || now - condition.LastSeen > Grace || now < condition.LastSeen)
        {
            _conditions[key] = condition = new Condition(now, minimum);
        }

        condition.LastSeen = now;
        if (metric is { } value)
        {
            condition.MetricSum += value;
            condition.MetricCount++;
        }

        return condition;
    }

    private static string Number(double value) => value.ToString("0", CultureInfo.InvariantCulture);

    private sealed class Condition(DateTimeOffset since, TimeSpan minimum)
    {
        public DateTimeOffset Since { get; } = since;
        public DateTimeOffset LastSeen { get; set; } = since;
        public double MetricSum { get; set; }
        public int MetricCount { get; set; }
        public double Average => MetricCount == 0 ? 0 : MetricSum / MetricCount;
        public bool IsActive => LastSeen - Since >= minimum;
        private InsightSeverity Severity { get; set; }
        private string Title { get; set; } = string.Empty;
        private string Detail { get; set; } = string.Empty;

        public void Set(InsightSeverity severity, string title, string detail)
        {
            Severity = severity;
            Title = title;
            Detail = detail;
        }

        public Insight ToInsight(string key) => new(key, Severity, Title, Detail, Since);
    }
}
