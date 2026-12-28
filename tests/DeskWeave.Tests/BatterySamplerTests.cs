using DeskWeave.Services;
using static DeskWeave.Interop.NativeMethods;

namespace DeskWeave.Tests;

public class BatterySamplerTests
{
    [Theory]
    [InlineData(1, 8, 64, uint.MaxValue, true, true, true, 64.0, null)]
    [InlineData(0, 2, 15, 3600u, false, true, false, 15.0, 60.0)]
    [InlineData(255, 128, 255, uint.MaxValue, null, false, false, null, null)]
    [InlineData(1, 255, 255, uint.MaxValue, true, null, false, null, null)]
    public void ToSupply_MapsWindowsPowerStatusFlags(
        int acLine, int flags, int percent, uint lifeTime,
        bool? onAc, bool? hasBattery, bool charging, double? expectedPercent, double? remainingMinutes)
    {
        var supply = BatterySampler.ToSupply(new SYSTEM_POWER_STATUS
        {
            ACLineStatus = (byte)acLine, BatteryFlag = (byte)flags, BatteryLifePercent = (byte)percent, BatteryLifeTime = lifeTime,
        });

        Assert.Equal(onAc, supply.OnAcPower);
        Assert.Equal(hasBattery, supply.HasBattery);
        Assert.Equal(charging, supply.Charging);
        Assert.Equal(expectedPercent, supply.Percent);
        Assert.Equal(remainingMinutes, supply.Remaining?.TotalMinutes);
    }
}
