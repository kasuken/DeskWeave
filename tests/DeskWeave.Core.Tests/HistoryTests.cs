using DeskWeave.Core.History;

namespace DeskWeave.Core.Tests;

public sealed class HistoryTests : IDisposable
{
    private static readonly TimeZoneInfo Zurich = WorldClock.FindZone("Europe/Zurich");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "DeskWeaveTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void NetworkAdd_AcrossLocalMidnight_StartsANewDay()
    {
        var tracker = new NetworkUsageTracker(null, Zurich);
        var beforeMidnight = new DateTimeOffset(2026, 12, 28, 22, 59, 0, TimeSpan.Zero);
        tracker.Load(beforeMidnight);

        tracker.Add(beforeMidnight, 1_000, 200);
        var sameDay = tracker.Add(beforeMidnight.AddSeconds(30), 500, null);
        var nextDay = tracker.Add(beforeMidnight.AddMinutes(1), 50, 5);

        Assert.Equal(new NetworkUsageDay(new DateOnly(2026, 12, 28), 1_500, 200), sameDay);
        Assert.Equal(new NetworkUsageDay(new DateOnly(2026, 12, 29), 50, 5), nextDay);
    }

    [Fact]
    public void NetworkLoad_AfterRestart_ContinuesOnlyTheSameLocalDay()
    {
        var file = Path.Combine(_folder, "network-usage.json");
        var morning = new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        var first = new NetworkUsageTracker(file, Zurich);
        first.Load(morning);
        first.Add(morning, 4_096, 1_024);
        first.Add(morning.AddSeconds(2), -10, null);
        first.Save();

        var restarted = new NetworkUsageTracker(file, Zurich);
        Assert.Equal(new NetworkUsageDay(new DateOnly(2026, 12, 28), 4_096, 1_024), restarted.Load(morning.AddHours(2)));
        Assert.Equal(new NetworkUsageDay(new DateOnly(2026, 12, 29), 0, 0),
            new NetworkUsageTracker(file, Zurich).Load(morning.AddDays(1)));
    }

    [Fact]
    public void ActivityRecord_WithinAnHour_AveragesCpuAndRanksAppsByCpuTime()
    {
        var history = new ActivityHistory(null, Zurich);
        var start = new DateTimeOffset(2026, 12, 28, 9, 10, 0, TimeSpan.Zero);
        history.Record(start, 20, Apps(("chrome", 10)));
        history.Record(start.AddSeconds(2), 40, Apps(("chrome", 5), ("node", 30)));
        history.Record(start.AddSeconds(4), 60, Apps(("node", 20), ("Chrome", 10)));

        var snapshot = history.Snapshot(start.AddSeconds(5));

        Assert.Equal(ActivityHistory.HourCount, snapshot.Hours.Count);
        var current = snapshot.Hours[^1];
        Assert.Equal(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(1)), current.Start);
        var activity = Assert.IsType<HourActivity>(current.Activity);
        Assert.Equal(40, activity.AverageCpu, 6);
        Assert.Equal(60, activity.PeakCpu);
        Assert.Equal("node", activity.BusiestApp);
        Assert.Equal([("node", 1.0), ("chrome", 0.3)], activity.TopApps.Select(app => (app.Name, app.CpuSeconds)));
        Assert.All(snapshot.Hours.SkipLast(1), hour => Assert.Null(hour.Activity));
    }

    [Fact]
    public void ActivityRecord_AfterSleepGap_DoesNotAttributeTheGapToApps()
    {
        var history = new ActivityHistory(null, Zurich);
        var start = new DateTimeOffset(2026, 12, 28, 9, 10, 0, TimeSpan.Zero);
        history.Record(start, 10, Apps(("node", 50)));
        history.Record(start.AddMinutes(20), 10, Apps(("node", 50)));

        var activity = history.Snapshot(start.AddMinutes(20)).Hours[^1].Activity!;

        Assert.Empty(activity.TopApps);
        Assert.Equal(10, activity.AverageCpu);
    }

    [Fact]
    public void ActivitySnapshot_DaylightSavingEnds_KeepsTheRepeatedLocalHourSeparate()
    {
        // Zurich falls back from 03:00 +02:00 to 02:00 +01:00 at 01:00 UTC, so 02:00-03:00 local happens twice.
        var history = new ActivityHistory(null, Zurich);
        var firstTwoThirty = new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);
        history.Record(firstTwoThirty.AddHours(-1), 10, Apps());
        history.Record(firstTwoThirty, 20, Apps());
        history.Record(firstTwoThirty.AddHours(1), 80, Apps());

        var hours = history.Snapshot(firstTwoThirty.AddHours(1)).Hours;

        Assert.Equal(
            [(1, 10.0), (2, 20.0), (2, 80.0)],
            hours.TakeLast(3).Select(hour => (hour.Start.Hour, hour.Activity!.AverageCpu)));
        Assert.Equal([TimeSpan.FromHours(2), TimeSpan.FromHours(2), TimeSpan.FromHours(1)],
            hours.TakeLast(3).Select(hour => hour.Start.Offset));
    }

    [Fact]
    public void ActivityLoad_SavedFile_KeepsRecentHoursAndDropsExpiredOnes()
    {
        var file = Path.Combine(_folder, "activity-history.json");
        var start = new DateTimeOffset(2026, 12, 28, 9, 10, 0, TimeSpan.Zero);
        var history = new ActivityHistory(file, Zurich);
        history.Record(start, 30, Apps());
        history.Record(start.AddSeconds(2), 50, Apps(("dotnet", 25)));
        history.Save();

        var reloaded = new ActivityHistory(file, Zurich);
        reloaded.Load(start.AddHours(3));
        var restored = reloaded.Snapshot(start.AddHours(3)).Hours[^4].Activity!;
        var expired = new ActivityHistory(file, Zurich);
        expired.Load(start.AddHours(25));

        Assert.Equal(40, restored.AverageCpu, 6);
        Assert.Equal("dotnet", restored.BusiestApp);
        Assert.False(expired.Snapshot(start.AddHours(25)).HasData);
    }

    [Fact]
    public void ActivityLoad_NullEntries_SkipsThemAndKeepsValidHours()
    {
        var file = Path.Combine(_folder, "activity-history.json");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(file, """
            {"Version":1,"Hours":[null,{"Start":"2026-12-28T09:00:00+00:00","CpuSum":60,"Samples":2,"Peak":40,
            "Apps":[null,{"Name":"dotnet","CpuSeconds":12}]}]}
            """);
        var now = new DateTimeOffset(2026, 12, 28, 10, 30, 0, TimeSpan.Zero);
        var history = new ActivityHistory(file, Zurich);

        history.Load(now);

        var hour = history.Snapshot(now).Hours[^2].Activity!;
        Assert.Equal(30, hour.AverageCpu, 6);
        Assert.Equal("dotnet", hour.BusiestApp);
    }

    [Fact]
    public void ActivitySave_BeforeAnyChange_LeavesTheSavedFileAlone()
    {
        var file = Path.Combine(_folder, "activity-history.json");
        Directory.CreateDirectory(_folder);
        File.WriteAllText(file, "saved");

        new ActivityHistory(file, Zurich).Save();

        Assert.Equal("saved", File.ReadAllText(file));
    }

    private static KeyValuePair<string, double>[] Apps(params (string Name, double Percent)[] apps) =>
        apps.Select(app => new KeyValuePair<string, double>(app.Name, app.Percent)).ToArray();

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
