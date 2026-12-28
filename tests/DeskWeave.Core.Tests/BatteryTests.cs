using DeskWeave.Core.Power;

namespace DeskWeave.Core.Tests;

public class BatteryTests
{
    [Fact]
    public void Combine_WindowsReportsNoBattery_ReturnsNull()
    {
        var supply = new PowerSupply(OnAcPower: true, HasBattery: false, Charging: false, Percent: null, Remaining: null);

        Assert.Null(BatteryMath.Combine(supply, []));
        Assert.Null(BatteryMath.Combine(supply with { HasBattery = null }, []));
    }

    [Fact]
    public void Combine_DischargingTwoPacks_SumsPowerAndCapacity()
    {
        var supply = new PowerSupply(false, true, false, 76, TimeSpan.FromMinutes(134));
        BatteryPack[] packs =
        [
            new(20_000, 40_000, 50_000, 0, 7_000, 300),
            new(10_000, 20_000, 25_000, 0, 5_400, 312),
        ];

        var reading = BatteryMath.Combine(supply, packs)!;

        Assert.Equal(new BatteryReading(76, BatteryState.Discharging, TimeSpan.FromMinutes(134), 12.4, 80, 312), reading);
        Assert.Equal("On battery · 2h 14m left", BatteryMath.Status(reading));
        Assert.Equal("12.4 W · Health 80% · 312 cycles", BatteryMath.Detail(reading));
    }

    [Fact]
    public void Combine_ChargingWithoutWindowsEstimate_EstimatesTimeToFullFromFirmware()
    {
        var supply = new PowerSupply(true, true, Charging: true, Percent: null, Remaining: null);

        var reading = BatteryMath.Combine(supply, [new(30_000, 60_000, 60_000, 30_000, 0, 0)])!;

        Assert.Equal(50, reading.Percent);
        Assert.Equal(BatteryState.Charging, reading.State);
        Assert.Equal(TimeSpan.FromHours(1), reading.TimeRemaining);
        Assert.Null(reading.CycleCount);
        Assert.Equal("Charging · full in ~1h 0m", BatteryMath.Status(reading));
    }

    [Theory]
    [InlineData(100d, BatteryState.Full, "Fully charged")]
    [InlineData(80d, BatteryState.PluggedIn, "Plugged in · not charging")]
    public void Combine_OnAcPowerNotCharging_DistinguishesFullFromHeld(double percent, BatteryState state, string status)
    {
        var reading = BatteryMath.Combine(new PowerSupply(true, true, false, percent, null), [])!;

        Assert.Equal(state, reading.State);
        Assert.Equal(status, BatteryMath.Status(reading));
        Assert.Equal(string.Empty, BatteryMath.Detail(reading));
    }

    [Fact]
    public void Combine_PackWithUnknownCapacity_HidesHealthInsteadOfGuessing()
    {
        var supply = new PowerSupply(false, true, false, 40, null);

        var reading = BatteryMath.Combine(supply, [new(10_000, 40_000, 50_000, 0, 0, 0), new(null, null, 50_000, 0, 0, 0)])!;

        Assert.Null(reading.HealthPercent);
        Assert.Null(reading.Watts);
        Assert.Null(reading.TimeRemaining);
        Assert.Equal("On battery", BatteryMath.Status(reading));
    }
}
