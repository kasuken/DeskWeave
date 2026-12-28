using System.Text.Json;

namespace DeskWeave.Core.History;

/// <summary>CPU time an app used in one hour, as seconds of the machine's total CPU capacity.</summary>
public sealed record AppUsage(string Name, double CpuSeconds);

/// <summary>One recorded hour: mean and peak total CPU, and the apps that used the most CPU.</summary>
public sealed record HourActivity(double AverageCpu, double PeakCpu, IReadOnlyList<AppUsage> TopApps)
{
    public string? BusiestApp => TopApps.Count > 0 ? TopApps[0].Name : null;
}

/// <summary>A local hour and its activity, or null when DeskWeave was not recording during that hour.</summary>
public sealed record HourSlot(DateTimeOffset Start, HourActivity? Activity);

public sealed record ActivitySnapshot(IReadOnlyList<HourSlot> Hours)
{
    public static readonly ActivitySnapshot Empty = new([]);

    public bool HasData => Hours.Any(hour => hour.Activity is not null);
}

/// <summary>
/// Keeps hourly CPU averages and the busiest apps for the last 24 local hours, recorded only while DeskWeave runs.
/// Apps are grouped by process name. The file holds at most 24 hours and five app names per hour.
/// </summary>
public sealed class ActivityHistory(string? file, TimeZoneInfo? zone = null)
{
    public const int HourCount = 24;
    public const int DisplayedAppsPerHour = 3;
    public const int StoredAppsPerHour = 5;
    public const int MaximumNameLength = 128;

    /// <summary>Longer gaps (sleep, a stalled sampler) are not attributed to any app.</summary>
    public static readonly TimeSpan MaximumGap = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<DateTimeOffset, Bucket> _buckets = [];
    private DateTimeOffset? _lastRecord;
    private DateTimeOffset? _savedAt;
    private bool _dirty;

    public void Load(DateTimeOffset now)
    {
        var document = Read();
        lock (_gate)
        {
            _buckets.Clear();
            _savedAt = now;
            var current = HourStart(now);
            foreach (var hour in document?.Hours ?? [])
            {
                if (hour is null)
                {
                    continue;
                }

                var start = hour.Start.ToUniversalTime();
                if (hour.Samples <= 0 || !double.IsFinite(hour.CpuSum) || hour.CpuSum < 0
                    || hour.CpuSum > 100.0 * hour.Samples || hour.Peak is < 0 or > 100 || !double.IsFinite(hour.Peak)
                    || start > current || start <= current.AddHours(-HourCount) || start.Ticks % TimeSpan.TicksPerMinute != 0)
                {
                    continue;
                }

                var bucket = new Bucket { CpuSum = hour.CpuSum, Samples = hour.Samples, Peak = hour.Peak };
                foreach (var app in (hour.Apps ?? []).Take(StoredAppsPerHour))
                {
                    if (app is not null && !string.IsNullOrWhiteSpace(app.Name) && app.Name.Length <= MaximumNameLength
                        && double.IsFinite(app.CpuSeconds) && app.CpuSeconds > 0)
                    {
                        bucket.Apps[app.Name] = bucket.Apps.GetValueOrDefault(app.Name) + app.CpuSeconds;
                    }
                }

                _buckets[start] = bucket;
            }
        }
    }

    /// <param name="cpu">Total CPU usage percentage for this sample, or null when unknown.</param>
    /// <param name="processCpu">Per-process CPU percentages of total capacity for this sample; names are grouped.</param>
    public void Record(DateTimeOffset now, double? cpu, IEnumerable<KeyValuePair<string, double>> processCpu)
    {
        ArgumentNullException.ThrowIfNull(processCpu);
        var hour = HourStart(now);
        lock (_gate)
        {
            Prune(hour);
            var elapsed = _lastRecord is { } last ? now - last : TimeSpan.Zero;
            if (elapsed < TimeSpan.Zero || elapsed > MaximumGap)
            {
                elapsed = TimeSpan.Zero;
            }

            _lastRecord = now;
            if (cpu is not { } total || !double.IsFinite(total))
            {
                return;
            }

            total = Math.Clamp(total, 0, 100);
            if (!_buckets.TryGetValue(hour, out var bucket))
            {
                _buckets[hour] = bucket = new Bucket();
            }

            bucket.CpuSum += total;
            bucket.Samples++;
            bucket.Peak = Math.Max(bucket.Peak, total);
            _dirty = true;
            if (elapsed <= TimeSpan.Zero)
            {
                return;
            }

            foreach (var (name, percent) in processCpu)
            {
                if (percent > 0 && double.IsFinite(percent) && !string.IsNullOrWhiteSpace(name) && name.Length <= MaximumNameLength)
                {
                    bucket.Apps[name] = bucket.Apps.GetValueOrDefault(name) + Math.Min(percent, 100) / 100 * elapsed.TotalSeconds;
                }
            }
        }
    }

    /// <summary>The last 24 local hours, oldest first, ending with the current hour.</summary>
    public ActivitySnapshot Snapshot(DateTimeOffset now)
    {
        var current = HourStart(now);
        lock (_gate)
        {
            var hours = new HourSlot[HourCount];
            for (var index = 0; index < HourCount; index++)
            {
                var start = current.AddHours(index - HourCount + 1);
                HourActivity? activity = null;
                if (_buckets.TryGetValue(start, out var bucket) && bucket.Samples > 0)
                {
                    activity = new HourActivity(
                        bucket.CpuSum / bucket.Samples,
                        bucket.Peak,
                        bucket.TopApps(DisplayedAppsPerHour));
                }

                hours[index] = new HourSlot(TimeZoneInfo.ConvertTime(start, Zone), activity);
            }

            return new ActivitySnapshot(hours);
        }
    }

    public void SaveIfDue(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_dirty || (_savedAt is { } saved && now - saved < SaveInterval && now >= saved))
            {
                return;
            }

            _savedAt = now;
        }

        Save();
    }

    /// <summary>Writes the history when it changed since the last save, so an unloaded history never replaces the file.</summary>
    public void Save()
    {
        Document document;
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            document = new Document(1, _buckets.OrderBy(pair => pair.Key)
                .Select(pair => new StoredHour(pair.Key, pair.Value.CpuSum, pair.Value.Samples, pair.Value.Peak,
                    pair.Value.TopApps(StoredAppsPerHour).ToArray()))
                .ToArray());
            _dirty = false;
        }

        if (file is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(document));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _dirty = true;
            }
        }
    }

    /// <summary>A missing, oversized or unreadable file starts an empty history.</summary>
    private Document? Read()
    {
        try
        {
            return file is not null && File.Exists(file) && new FileInfo(file).Length <= 262_144
                ? JsonSerializer.Deserialize<Document>(File.ReadAllText(file))
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The UTC instant at which the local hour containing <paramref name="now"/> began. Each local hour gets its own key,
    /// including the repeated hour when daylight saving time ends.
    /// </summary>
    private DateTimeOffset HourStart(DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, Zone);
        return local.AddTicks(-(local.Ticks % TimeSpan.TicksPerHour)).ToUniversalTime();
    }

    /// <summary>Resolved on every call, so a change of the Windows time zone applies without a restart.</summary>
    private TimeZoneInfo Zone => zone ?? TimeZoneInfo.Local;

    private void Prune(DateTimeOffset currentHour)
    {
        var oldest = currentHour.AddHours(-HourCount + 1);
        foreach (var key in _buckets.Keys.Where(key => key < oldest || key > currentHour).ToArray())
        {
            _buckets.Remove(key);
            _dirty = true;
        }
    }

    private sealed class Bucket
    {
        public double CpuSum { get; set; }
        public int Samples { get; set; }
        public double Peak { get; set; }
        public Dictionary<string, double> Apps { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<AppUsage> TopApps(int count) =>
            Apps.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(count)
                .Select(pair => new AppUsage(pair.Key, Math.Round(pair.Value, 3))).ToArray();
    }

    private sealed record Document(int Version, StoredHour[] Hours);

    private sealed record StoredHour(DateTimeOffset Start, double CpuSum, int Samples, double Peak, AppUsage[]? Apps);
}
