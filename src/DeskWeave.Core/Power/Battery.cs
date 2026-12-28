using System.Globalization;

namespace DeskWeave.Core.Power;

public enum BatteryState
{
    Unknown,
    Discharging,
    Charging,
    PluggedIn,
    Full,
}

/// <summary>
/// System-wide power status as reported by Windows. Null members are unknown; <see cref="HasBattery"/> is false only
/// when Windows explicitly reports that there is no system battery.
/// </summary>
public sealed record PowerSupply(bool? OnAcPower, bool? HasBattery, bool Charging, double? Percent, TimeSpan? Remaining);

/// <summary>One battery's firmware readings. Capacities are in mWh and rates in mW; null members are unknown.</summary>
public sealed record BatteryPack(
    long? RemainingMilliwattHours,
    long? FullChargeMilliwattHours,
    long? DesignMilliwattHours,
    long? ChargeMilliwatts,
    long? DischargeMilliwatts,
    int? CycleCount);

/// <summary>Combined reading for every installed battery.</summary>
public sealed record BatteryReading(
    double? Percent,
    BatteryState State,
    TimeSpan? TimeRemaining,
    double? Watts,
    double? HealthPercent,
    int? CycleCount);

public static class BatteryMath
{
    private static readonly TimeSpan MaximumPlausibleTime = TimeSpan.FromHours(48);

    /// <summary>Returns null when Windows reports no battery or nothing is known about one.</summary>
    public static BatteryReading? Combine(PowerSupply supply, IReadOnlyList<BatteryPack> packs)
    {
        ArgumentNullException.ThrowIfNull(supply);
        ArgumentNullException.ThrowIfNull(packs);
        if (supply.HasBattery == false || (supply.HasBattery is null && packs.Count == 0))
        {
            return null;
        }

        var remaining = Sum(packs, p => p.RemainingMilliwattHours);
        var full = Sum(packs, p => p.FullChargeMilliwattHours);
        var design = Sum(packs, p => p.DesignMilliwattHours);
        var charge = Sum(packs, p => p.ChargeMilliwatts);
        var discharge = Sum(packs, p => p.DischargeMilliwatts);

        var percent = supply.Percent is { } reported and >= 0 and <= 100
            ? reported
            : remaining is { } r && full is > 0 ? Math.Clamp(Math.Round(100.0 * r / full.Value), 0, 100) : (double?)null;

        var state = (supply.Charging || charge is > 0) && supply.OnAcPower != false ? BatteryState.Charging
            : supply.OnAcPower == true ? percent >= 100 ? BatteryState.Full : BatteryState.PluggedIn
            : supply.OnAcPower == false ? BatteryState.Discharging
            : BatteryState.Unknown;

        double? watts = state switch
        {
            BatteryState.Charging when charge is > 0 => charge.Value / 1000.0,
            BatteryState.Discharging when discharge is > 0 => discharge.Value / 1000.0,
            _ => null,
        };

        TimeSpan? time = state switch
        {
            BatteryState.Discharging => supply.Remaining
                ?? (remaining is { } left && discharge is > 0 ? TimeSpan.FromHours((double)left / discharge.Value) : null),
            BatteryState.Charging when full is { } capacity && remaining is { } now && capacity > now && charge is > 0 =>
                TimeSpan.FromHours((double)(capacity - now) / charge.Value),
            _ => null,
        };
        if (time is { } t && (t <= TimeSpan.Zero || t > MaximumPlausibleTime))
        {
            time = null;
        }

        double? health = full is > 0 && design is > 0 ? Math.Min(100, Math.Round(100.0 * full.Value / design.Value)) : null;
        int? cycles = packs.Select(p => p.CycleCount).Where(c => c is > 0).Max();
        return new BatteryReading(percent, state, time, watts, health, cycles);
    }

    public static string Status(BatteryReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        return reading.State switch
        {
            BatteryState.Discharging when reading.TimeRemaining is { } left => $"On battery · {Formatting.Duration(left)} left",
            BatteryState.Discharging => "On battery",
            BatteryState.Charging when reading.TimeRemaining is { } toFull => $"Charging · full in ~{Formatting.Duration(toFull)}",
            BatteryState.Charging => "Charging",
            BatteryState.Full => "Fully charged",
            BatteryState.PluggedIn => "Plugged in · not charging",
            _ => "Battery",
        };
    }

    /// <summary>Power draw, health and cycle count, omitting values the firmware does not report.</summary>
    public static string Detail(BatteryReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        var parts = new List<string>(3);
        if (reading.Watts is { } watts)
        {
            parts.Add(watts.ToString("0.0", CultureInfo.InvariantCulture) + " W");
        }

        if (reading.HealthPercent is { } health)
        {
            parts.Add("Health " + health.ToString("0", CultureInfo.InvariantCulture) + "%");
        }

        if (reading.CycleCount is { } cycles)
        {
            parts.Add(cycles.ToString(CultureInfo.InvariantCulture) + (cycles == 1 ? " cycle" : " cycles"));
        }

        return string.Join(" · ", parts);
    }

    private static long? Sum(IReadOnlyList<BatteryPack> packs, Func<BatteryPack, long?> value)
    {
        if (packs.Count == 0)
        {
            return null;
        }

        long total = 0;
        foreach (var pack in packs)
        {
            if (value(pack) is not { } amount || amount < 0)
            {
                return null;
            }

            total += amount;
        }

        return total;
    }
}
