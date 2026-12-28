using DeskWeave.Core.AiQuota;
using DeskWeave.Core.Insights;

namespace DeskWeave.Core.Tests;

public class InsightEngineTests
{
    private const long MiB = 1024 * 1024;
    private const long GiB = 1024 * MiB;
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Observe_ProcessBusyForTenMinutes_ReportsOnlyAfterThresholdAndToleratesAShortDip()
    {
        var engine = new InsightEngine();
        for (var second = 0; second < 600; second += 2)
        {
            var dip = second is >= 300 and < 320;
            Observe(engine, Start.AddSeconds(second), new ProcessReading(42, "node", dip ? 1 : 30, null));
        }

        Assert.Empty(engine.Current());

        Observe(engine, Start.AddSeconds(600), new ProcessReading(42, "node", 30, null));

        var insight = Assert.Single(engine.Current());
        Assert.Equal(InsightSeverity.Warning, insight.Severity);
        Assert.Equal("node is keeping the CPU busy", insight.Title);
        Assert.Equal("Avg 30% CPU · ≈1.2 cores", insight.Detail);
        Assert.Equal(Start, insight.Since);
        Assert.False(insight.Resolved);
    }

    [Fact]
    public void Observe_ConditionEnds_KeepsItAsResolvedForFifteenMinutes()
    {
        var engine = new InsightEngine();
        for (var second = 0; second <= 600; second += 2)
        {
            Observe(engine, Start.AddSeconds(second), new ProcessReading(42, "node", 30, null));
        }

        var lastBusy = Start.AddSeconds(600);
        Observe(engine, lastBusy.AddSeconds(20), new ProcessReading(42, "node", 0, null));
        Assert.False(Assert.Single(engine.Current()).Resolved);

        Observe(engine, lastBusy.AddSeconds(40), new ProcessReading(42, "node", 0, null));
        var resolved = Assert.Single(engine.Current());
        Assert.Equal(lastBusy, resolved.ResolvedAt);

        Observe(engine, lastBusy.AddMinutes(16), new ProcessReading(42, "node", 0, null));
        Assert.Empty(engine.Current());
    }

    [Fact]
    public void Observe_WorkingSetKeepsGrowing_ReportsTheGrowth()
    {
        var engine = new InsightEngine();
        for (var second = 0; second <= 19 * 60; second += 10)
        {
            var bytes = 1024 * MiB + second / 60 * 100 * MiB;
            Observe(engine, Start.AddSeconds(second), new ProcessReading(7, "dotnet", 0, bytes));
        }

        var insight = Assert.Single(engine.Current());
        Assert.Equal("dotnet memory keeps growing", insight.Title);
        Assert.Equal("+1.9 GB in 19m · now 2.9 GB", insight.Detail);
    }

    [Fact]
    public void Observe_StableWorkingSet_ReportsNothing()
    {
        var engine = new InsightEngine();
        for (var second = 0; second <= 30 * 60; second += 10)
        {
            Observe(engine, Start.AddSeconds(second), new ProcessReading(7, "dotnet", 0, 3000 * MiB));
        }

        Assert.Empty(engine.Current());
    }

    [Fact]
    public void Current_CriticalDiskAndHighQuota_ListsCriticalFirst()
    {
        var engine = new InsightEngine();
        engine.SetQuotas(
        [
            new ProviderQuota(QuotaProviders.Codex, "Codex", "Plus",
                [new QuotaLimit("5h", 92, Start.AddHours(2), Identity: "primary")], null, Start),
        ], null);

        engine.Observe(Reading(Start) with { Drives = [new("C:", 512 * MiB, 500L * 1024 * MiB, true)] });

        Assert.Equal(
            [
                (InsightSeverity.Critical, "C: is almost full", "512 MB free (0%)"),
                (InsightSeverity.Warning, "Codex 5h is 92% used", "Resets in 2h 0m"),
            ],
            engine.Current().Select(insight => (insight.Severity, insight.Title, insight.Detail)));
    }

    [Theory]
    [InlineData(4 * 1024, 40 * 1024, true, InsightSeverity.Warning)] // Exactly 10%, but under 5 GiB.
    [InlineData(900, 20 * 1024, true, InsightSeverity.Critical)] // 4.4%, but under 1 GiB.
    [InlineData(15 * 1024, 500 * 1024, true, InsightSeverity.Warning)] // Exactly 3%.
    [InlineData(50 * 1024, 500 * 1024, true, null)] // Exactly 10% and plenty of space.
    [InlineData(9 * 1024, 100 * 1024, false, InsightSeverity.Warning)]
    [InlineData(10 * 1024, 100 * 1024, false, null)] // Exactly 10%.
    [InlineData(3 * 1024, 100 * 1024, false, InsightSeverity.Warning)] // Exactly 3%.
    [InlineData(2 * 1024, 100 * 1024, false, InsightSeverity.Critical)]
    [InlineData(10 * 1024, 4000 * 1024, false, InsightSeverity.Warning)] // 0.25%, but 5 GiB or more is not critical.
    [InlineData(300 * 1024, 4000 * 1024, false, null)] // 7.5% of a large drive is still 300 GiB.
    [InlineData(1 * 1024, 8 * 1024, false, null)] // 12.5% of a small drive.
    public void Observe_DriveSpace_WarnsAtTheDocumentedLimits(long freeMiB, long totalMiB, bool isSystem,
        InsightSeverity? expected)
    {
        var engine = new InsightEngine();

        engine.Observe(Reading(Start) with { Drives = [new("X:", freeMiB * MiB, totalMiB * MiB, isSystem)] });

        Assert.Equal(expected, engine.Current().SingleOrDefault()?.Severity);
    }

    [Fact]
    public void Observe_SeveralDrives_ReportsEachLowDriveSeparately()
    {
        var engine = new InsightEngine();

        engine.Observe(Reading(Start) with
        {
            Drives =
            [
                new("C:", 200 * GiB, 500 * GiB, true),
                new("D:", 12 * GiB, 200 * GiB, false),
                new("E:", 300 * GiB, 4000 * GiB, false),
                new("F:", 4 * GiB, 200 * GiB, false),
            ],
        });

        Assert.Equal(
            [
                (InsightSeverity.Critical, "F: is almost full", "4.0 GB free (2%)"),
                (InsightSeverity.Warning, "D: is almost full", "12.0 GB free (6%)"),
            ],
            engine.Current().Select(insight => (insight.Severity, insight.Title, insight.Detail)));
    }

    [Fact]
    public void Observe_DriveNoLongerListed_DropsItsItemInsteadOfResolvingIt()
    {
        var engine = new InsightEngine();
        var system = Reading(Start).Drives[0];
        engine.Observe(Reading(Start) with { Drives = [system, new("E:", 1 * GiB, 100 * GiB, false)] });
        Assert.Equal("E: is almost full", Assert.Single(engine.Current()).Title);

        engine.Observe(Reading(Start.AddSeconds(2)));
        engine.Observe(Reading(Start.AddMinutes(1)));

        Assert.Empty(engine.Current());
    }

    [Fact]
    public void Observe_ExhaustedQuotaAndStaleQuota_ReportsOnlyTheFreshLimit()
    {
        var engine = new InsightEngine();
        engine.SetQuotas(
        [
            new ProviderQuota(QuotaProviders.Claude, "Claude", "Max",
                [new QuotaLimit("7d", 100, Start.AddDays(2), Identity: "seven_day")], null, Start),
            new ProviderQuota(QuotaProviders.Codex, "Codex", "Plus",
                [new QuotaLimit("5h", 99, Start.AddHours(1), Identity: "primary")], null, Start, Stale: true),
        ], null);

        engine.Observe(Reading(Start));

        var insight = Assert.Single(engine.Current());
        Assert.Equal((InsightSeverity.Critical, "Claude 7d limit reached", "Resets in 2d 0h"),
            (insight.Severity, insight.Title, insight.Detail));
    }

    [Fact]
    public void Observe_DevServerIdleOverAnHour_ReportsOnlyThatServer()
    {
        var engine = new InsightEngine();
        engine.SetIdleServers(
        [
            new IdleServer("api", [5000, 5001], TimeSpan.FromMinutes(75)),
            new IdleServer("web", [5173], TimeSpan.FromMinutes(40)),
        ]);

        engine.Observe(Reading(Start));

        var insight = Assert.Single(engine.Current());
        Assert.Equal((InsightSeverity.Info, "api idle for 1h 15m", "api :5000"), (insight.Severity, insight.Title, insight.Detail));

        engine.ClearIdleServers();
        engine.Observe(Reading(Start.AddMinutes(1)));
        Assert.Empty(engine.Current());
    }

    [Fact]
    public void Observe_QuotaReadingTurnsStale_ForgetsTheItemWithoutResolvingIt()
    {
        var engine = new InsightEngine();
        engine.SetQuotas(
        [
            new ProviderQuota(QuotaProviders.Codex, "Codex", "Plus",
                [new QuotaLimit("5h", 95, Start.AddHours(2), Identity: "primary")], null, Start),
        ], null);

        engine.Observe(Reading(Start));
        Assert.Equal("Codex 5h is 95% used", Assert.Single(engine.Current()).Title);

        engine.Observe(Reading(Start.AddMinutes(11)));
        Assert.Empty(engine.Current());
    }

    [Fact]
    public void Observe_LowBatteryOnlyWhileDischarging()
    {
        var engine = new InsightEngine();

        engine.Observe(Reading(Start) with { BatteryPercent = 8, OnBattery = false });
        Assert.Empty(engine.Current());

        engine.Observe(Reading(Start.AddSeconds(2)) with
        {
            BatteryPercent = 8, OnBattery = true, BatteryRemaining = TimeSpan.FromMinutes(12),
        });
        var insight = Assert.Single(engine.Current());
        Assert.Equal((InsightSeverity.Critical, "Battery at 8%", "About 12m left · plug in soon"),
            (insight.Severity, insight.Title, insight.Detail));
    }

    private static void Observe(InsightEngine engine, DateTimeOffset at, params ProcessReading[] processes) =>
        engine.Observe(Reading(at) with { Processes = processes });

    private static MachineReading Reading(DateTimeOffset at) =>
        new(at, 4, 40, 50, [new DriveSpace("C:", 200L * 1024 * MiB, 500L * 1024 * MiB, true)], 50, null, false, null, []);
}
