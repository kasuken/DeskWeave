using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using DeskWeave.Core.Power;
using static DeskWeave.Interop.NativeMethods;

namespace DeskWeave.Services;

/// <summary>
/// Reads Windows power status every sample and battery firmware readings from the root\wmi battery classes: charge
/// and rates at most every 15 seconds, and the slowly changing capacities and cycle count every 10 minutes. Returns
/// null on PCs without a battery. Not thread-safe.
/// </summary>
public sealed class BatterySampler
{
    private static readonly TimeSpan FirmwareInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FirmwareRetry = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DetailInterval = TimeSpan.FromMinutes(10);
    private IReadOnlyList<BatteryPack> _packs = [];
    private TimeSpan _nextFirmwareRead;
    private TimeSpan _nextDetailRead;
    private Dictionary<string, Dictionary<string, object?>>? _full;
    private Dictionary<string, Dictionary<string, object?>>? _design;
    private Dictionary<string, Dictionary<string, object?>>? _cycles;

    public BatteryReading? Sample(TimeSpan now)
    {
        var supply = ReadSupply();
        if (supply.HasBattery == false)
        {
            _packs = [];
            return null;
        }

        if (now >= _nextFirmwareRead)
        {
            var packs = ReadPacks(now);
            _packs = packs ?? [];
            _nextFirmwareRead = now + (packs is null ? FirmwareRetry : FirmwareInterval);
        }

        return BatteryMath.Combine(supply, _packs);
    }

    internal static PowerSupply ToSupply(SYSTEM_POWER_STATUS status) => new(
        status.ACLineStatus switch { 0 => false, 1 => true, _ => null },
        status.BatteryFlag == 255 ? null : (status.BatteryFlag & 128) == 0,
        status.BatteryFlag != 255 && (status.BatteryFlag & 8) != 0,
        status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : null,
        status.BatteryLifeTime == uint.MaxValue ? null : TimeSpan.FromSeconds(status.BatteryLifeTime));

    private static PowerSupply ReadSupply() =>
        GetSystemPowerStatus(out var status) ? ToSupply(status) : new PowerSupply(null, null, false, null, null);

    /// <summary>Null when the firmware classes are unavailable; the Windows power status is still used.</summary>
    private IReadOnlyList<BatteryPack>? ReadPacks(TimeSpan now)
    {
        var status = Query("SELECT InstanceName, RemainingCapacity, ChargeRate, DischargeRate FROM BatteryStatus");
        if (status is null || status.Count == 0)
        {
            return null;
        }

        // Optional classes that some firmware lacks are retried on this slower schedule too.
        if (now >= _nextDetailRead)
        {
            _full = Query("SELECT InstanceName, FullChargedCapacity FROM BatteryFullChargedCapacity");
            _design = Query("SELECT InstanceName, DesignedCapacity FROM BatteryStaticData");
            _cycles = Query("SELECT InstanceName, CycleCount FROM BatteryCycleCount");
            _nextDetailRead = now + DetailInterval;
        }

        var full = _full;
        var design = _design;
        var cycles = _cycles;
        return status.Select(pair => new BatteryPack(
            Number(pair.Value, "RemainingCapacity"),
            full?.GetValueOrDefault(pair.Key) is { } f ? Number(f, "FullChargedCapacity") : null,
            design?.GetValueOrDefault(pair.Key) is { } d ? Number(d, "DesignedCapacity") : null,
            Number(pair.Value, "ChargeRate"),
            Number(pair.Value, "DischargeRate"),
            cycles?.GetValueOrDefault(pair.Key) is { } c && Number(c, "CycleCount") is { } count and <= int.MaxValue
                ? (int)count
                : null)).ToArray();
    }

    private static Dictionary<string, Dictionary<string, object?>>? Query(string query)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi", query,
                new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(2) });
            using var results = search.Get();
            var rows = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
            foreach (var result in results)
            {
                using (result)
                {
                    var values = result.Properties.Cast<PropertyData>().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
                    if (values.GetValueOrDefault("InstanceName") is string instance)
                    {
                        rows[instance] = values;
                    }
                }
            }

            return rows;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Battery firmware telemetry unavailable ({0}): {1}", query, ex.Message);
            return null;
        }
    }

    /// <summary>WMI reports unknown capacities as 0xFFFFFFFF; those and negative rates are treated as unknown.</summary>
    private static long? Number(Dictionary<string, object?> values, string name) => values.GetValueOrDefault(name) switch
    {
        uint value when value != uint.MaxValue => value,
        int value when value >= 0 => value,
        ulong value when value < uint.MaxValue => (long)value,
        long value when value >= 0 => value,
        _ => null,
    };
}
