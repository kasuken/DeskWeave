using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DeskWeave.Core;
using DeskWeave.Core.History;
using DeskWeave.Core.Power;
using static DeskWeave.Interop.NativeMethods;

namespace DeskWeave.Services;

/// <summary>
/// Physical memory use. Commit is the Windows commit charge against its limit (RAM plus page files); compressed is
/// the Memory Compression store; page file values are the space in use and allocated. Null members are unknown.
/// </summary>
public sealed record MemorySample(long Used, long Total, double Percent)
{
    public long? CommitUsed { get; init; }
    public long? CommitLimit { get; init; }
    public long? Compressed { get; init; }
    public long? PageFileUsed { get; init; }
    public long? PageFileTotal { get; init; }

    public double? CommitPercent => CommitUsed is { } used && CommitLimit is > 0 and { } limit
        ? Math.Round(100.0 * used / limit, 1)
        : null;
}

/// <summary>Space on one drive. Read and write rates are only measured for the Windows drive.</summary>
public sealed record DiskSample(string Path, long Total, long Used, long Available, double Percent, double? ReadRate, double? WriteRate)
{
    public bool IsSystem { get; init; }
}

public sealed record FanSample(string Name, double Rpm);

public sealed record NetworkSample(
    bool Connected,
    string Kind,
    string Name,
    string Interface,
    string Address,
    double? Download,
    double? Upload)
{
    /// <summary>Bytes received since the previous sample on the same interface; null on the first sample or a reset.</summary>
    public long? ReceivedDelta { get; init; }

    public long? SentDelta { get; init; }
}

public sealed record SystemSample(
    double? Cpu,
    int LogicalProcessors,
    MemorySample? Memory,
    DiskSample? Disk,
    double? CpuTemperature,
    double? SsdTemperature,
    NetworkSample Network,
    IReadOnlyList<AcceleratorSample> Accelerators)
{
    public IReadOnlyList<ProcessUsage> Processes { get; init; } = [];
    public IReadOnlyList<FanSample> SystemFans { get; init; } = [];

    /// <summary>Every ready fixed drive, starting with the Windows drive (<see cref="Disk"/>), then by letter.</summary>
    public IReadOnlyList<DiskSample> Drives { get; init; } = [];

    public BatteryReading? Battery { get; init; }

    /// <summary>Today's transfer total, added by the host when network history is recorded.</summary>
    public NetworkUsageDay? NetworkToday { get; init; }

    public IEnumerable<FanSample> Fans => SystemFans.Concat(
        Accelerators.Where(a => a.FanRpm.HasValue).Select(a => new FanSample(a.Name, a.FanRpm!.Value)));
}

/// <summary>
/// Local-only telemetry sampler. Unsupported or unreadable values stay null and render as N/A.
/// Not thread-safe: call <see cref="Sample"/> from a single background loop.
/// </summary>
public sealed partial class SystemMetricsSampler : IDisposable
{
    private readonly string _diskPath = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly AcceleratorSampler _accelerators = new();
    private readonly ProcessMetricsSampler _processes = new();
    private readonly BatterySampler _battery = new();
    private static readonly TimeSpan DriveScanInterval = TimeSpan.FromSeconds(10);
    private IReadOnlyList<DiskSample> _otherDrives = [];
    private Task<IReadOnlyList<DiskSample>>? _driveScan;
    private TimeSpan _nextDriveScan;

    private CpuTimes? _previousCpu;
    private (long Received, long Sent)? _previousNetwork;
    private string _previousInterface = string.Empty;
    private TimeSpan _previousTime;

    private PerformanceCounter? _diskRead;
    private PerformanceCounter? _diskWrite;
    private bool _diskPrimed;
    private bool _diskCountersFailing;
    private List<PerformanceCounter> _thermalZones = [];
    private bool _sensorsOpened;
    private TimeSpan _nextTachometerProbe;
    private TimeSpan _nextPageFileProbe;
    private (long Used, long Total)? _pageFile;

    private readonly WifiConnectionCache _wifi = new(ReadWifi);
    private WifiConnectionMonitor? _wifiMonitor;

    public SystemSample Sample()
    {
        var now = _clock.Elapsed;
        var elapsed = _previousTime == TimeSpan.Zero ? TimeSpan.Zero : now - _previousTime;
        if (!_sensorsOpened)
        {
            // Performance counters are slow to open, so this happens once, on the sampling thread.
            OpenSensors();
            _sensorsOpened = true;
        }

        var currentCpu = ReadCpuTimes();
        var cpu = Rates.CpuUsage(_previousCpu, currentCpu);
        _previousCpu = currentCpu;

        var network = SampleNetwork(elapsed);
        _previousTime = now;

        var accelerators = _accelerators.Sample();
        var processes = _processes.Sample(_accelerators.ProcessUtilization, _accelerators.ProcessUtilizationAvailable);
        var disk = ReadDisk();
        return new SystemSample(cpu, Environment.ProcessorCount, ReadMemory(now, processes), disk, ReadCpuTemperature(),
            null, network, accelerators)
        {
            Processes = processes,
            Drives = disk is null ? ReadOtherDrives(now) : [disk, .. ReadOtherDrives(now)],
            SystemFans = ReadSystemFans(now),
            Battery = _battery.Sample(now),
        };
    }

    private IReadOnlyList<FanSample> ReadSystemFans(TimeSpan now)
    {
        if (now < _nextTachometerProbe) return [];

        try
        {
            // Win32_Fan.DesiredSpeed is a target, not a measured RPM.
            using var search = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT Name, DeviceID, CurrentReading FROM CIM_Tachometer",
                new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(1) });
            using var sensors = search.Get();
            var fans = new List<FanSample>();
            foreach (var sensor in sensors)
            {
                using (sensor)
                {
                    if (sensor["CurrentReading"] is int rpm and >= 0)
                    {
                        var name = sensor["Name"] as string;
                        fans.Add(new(string.IsNullOrWhiteSpace(name) ? sensor["DeviceID"] as string ?? "System fan" : name, rpm));
                    }
                }
            }

            if (fans.Count > 0) return fans;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("System fan telemetry unavailable: {0}", ex.Message);
        }

        _nextTachometerProbe = now + TimeSpan.FromSeconds(30);
        return [];
    }

    private static CpuTimes? ReadCpuTimes() =>
        GetSystemTimes(out var idle, out var kernel, out var user) ? new CpuTimes(idle, kernel, user) : null;

    private MemorySample? ReadMemory(TimeSpan now, IReadOnlyList<ProcessUsage> processes)
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return null;
        }

        var used = (long)(status.ullTotalPhys - status.ullAvailPhys);
        var total = (long)status.ullTotalPhys;

        // The Memory Compression process's working set is the compressed store, as Task Manager reports it.
        var compressed = processes.FirstOrDefault(p => p.Name == "Memory Compression")?.WorkingSet;
        var pageFile = ReadPageFile(now);
        return new MemorySample(used, total, Math.Round(100.0 * used / total, 1))
        {
            CommitLimit = status.ullTotalPageFile > 0 ? (long)status.ullTotalPageFile : null,
            CommitUsed = status.ullTotalPageFile > 0 ? (long)(status.ullTotalPageFile - status.ullAvailPageFile) : null,
            Compressed = compressed,
            PageFileUsed = pageFile?.Used,
            PageFileTotal = pageFile?.Total,
        };
    }

    /// <summary>Page file use from Win32_PageFileUsage, refreshed every 30 seconds; (0, 0) when there is no page file.</summary>
    private (long Used, long Total)? ReadPageFile(TimeSpan now)
    {
        if (now < _nextPageFileProbe)
        {
            return _pageFile;
        }

        _nextPageFileProbe = now + TimeSpan.FromSeconds(30);
        try
        {
            using var search = new ManagementObjectSearcher(@"root\cimv2",
                "SELECT AllocatedBaseSize, CurrentUsage FROM Win32_PageFileUsage",
                new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(1) });
            using var files = search.Get();
            long used = 0, total = 0;
            foreach (var file in files)
            {
                using (file)
                {
                    // Both values are reported in megabytes.
                    total += Convert.ToInt64(file["AllocatedBaseSize"] ?? 0u) * 1024 * 1024;
                    used += Convert.ToInt64(file["CurrentUsage"] ?? 0u) * 1024 * 1024;
                }
            }

            _pageFile = (used, total);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Page file telemetry unavailable: {0}", ex.Message);
            _pageFile = null;
            _nextPageFileProbe = now + TimeSpan.FromMinutes(10);
        }

        return _pageFile;
    }

    private DiskSample? ReadDisk()
    {
        if (ReadSpace(_diskPath) is not { } disk)
        {
            return null;
        }

        double? read = null, write = null;
        if (_diskRead is not null && _diskWrite is not null)
        {
            try
            {
                // Rate counters need two samples; the first reading is always zero.
                var r = _diskRead.NextValue();
                var w = _diskWrite.NextValue();
                if (_diskPrimed)
                {
                    read = Math.Round(r);
                    write = Math.Round(w);
                }

                _diskPrimed = true;
                _diskCountersFailing = false;
            }
            catch (InvalidOperationException ex)
            {
                // Rates stay unknown while the counters fail; the drive's space is still reported.
                if (!_diskCountersFailing)
                {
                    Trace.TraceWarning("Disk I/O counters unavailable: {0}", ex.Message);
                }

                _diskCountersFailing = true;
            }
        }

        return disk with { ReadRate = read, WriteRate = write, IsSystem = true };
    }

    /// <summary>
    /// Fixed drives other than the Windows drive. They are rescanned every 10 seconds in the background, so a slow or
    /// hung disk delays only its own row; until a scan finishes, the previous list is shown.
    /// </summary>
    private IReadOnlyList<DiskSample> ReadOtherDrives(TimeSpan now)
    {
        if (_driveScan is { IsCompleted: true } finished)
        {
            if (finished.IsCompletedSuccessfully)
            {
                _otherDrives = finished.Result;
            }
            else
            {
                Trace.TraceWarning("Drive scan failed: {0}", finished.Exception?.GetBaseException().Message);
            }

            _driveScan = null;
        }

        if (_driveScan is null && now >= _nextDriveScan)
        {
            _nextDriveScan = now + DriveScanInterval;
            var systemRoot = _diskPath;
            _driveScan = Task.Run(() => ScanOtherDrives(systemRoot));
        }

        return _otherDrives;
    }

    private static IReadOnlyList<DiskSample> ScanOtherDrives(string systemRoot)
    {
        (string Root, DriveType Type)[] drives;
        try
        {
            drives = [.. DriveInfo.GetDrives().Select(drive => (drive.Name, drive.DriveType))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Drive list unavailable: {0}", ex.Message);
            return [];
        }

        return [.. OtherFixedRoots(drives, systemRoot, IsSubstitutedDrive).Select(ReadSpace).OfType<DiskSample>()];
    }

    /// <summary>
    /// Roots of fixed drives other than <paramref name="systemRoot"/>, in letter order. Network, removable and optical
    /// drives are skipped because an offline share or empty slot can stall a read, and <c>subst</c> letters are skipped
    /// because they repeat the drive they point into.
    /// </summary>
    internal static IReadOnlyList<string> OtherFixedRoots(
        IEnumerable<(string Root, DriveType Type)> drives, string systemRoot, Func<string, bool> isSubstitute) =>
        [.. drives
            .Where(drive => drive.Type == DriveType.Fixed
                            && !string.Equals(drive.Root, systemRoot, StringComparison.OrdinalIgnoreCase))
            .Select(drive => drive.Root)
            .Where(root => !isSubstitute(root))
            .Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>True for a letter created with <c>subst</c>, whose DOS device points at a folder rather than a volume.</summary>
    private static unsafe bool IsSubstitutedDrive(string root)
    {
        Span<char> target = stackalloc char[1024];
        uint length;
        fixed (char* buffer = target)
        {
            length = QueryDosDevice(root.TrimEnd('\\'), buffer, (uint)target.Length);
        }

        return length > 0 && target.StartsWith(@"\??\", StringComparison.Ordinal);
    }

    /// <summary>Null when the drive is not ready or cannot be read, such as a locked BitLocker volume.</summary>
    private static DiskSample? ReadSpace(string root)
    {
        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
            {
                return null;
            }

            var total = drive.TotalSize;
            var used = total - drive.TotalFreeSpace;
            var available = drive.AvailableFreeSpace;
            var denominator = used + available;
            var percent = denominator > 0 ? Math.Round(100.0 * used / denominator, 1) : 0;
            return new DiskSample(root.TrimEnd('\\'), total, used, available, percent, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private double? ReadCpuTemperature()
    {
        double? hottest = null;
        foreach (var zone in _thermalZones)
        {
            try
            {
                // Thermal Zone Information reports Kelvin; ignore placeholders and implausible values.
                var celsius = zone.NextValue() - 273.15;
                if (celsius is > 0 and < 150 && (hottest is null || celsius > hottest))
                {
                    hottest = Math.Round(celsius, 1);
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        return hottest;
    }

    private void OpenSensors()
    {
        DisposeSensors();
        try
        {
            // LogicalDisk counts only the Windows volume; PhysicalDisk would add other partitions on the same disk,
            // which have their own rows.
            var drive = _diskPath.TrimEnd('\\');
            if (new PerformanceCounterCategory("LogicalDisk").InstanceExists(drive))
            {
                _diskRead = new PerformanceCounter("LogicalDisk", "Disk Read Bytes/sec", drive, readOnly: true);
                _diskWrite = new PerformanceCounter("LogicalDisk", "Disk Write Bytes/sec", drive, readOnly: true);
            }
            else
            {
                _diskRead = _diskWrite = null;
            }

            _diskPrimed = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _diskRead = _diskWrite = null;
        }

        try
        {
            _thermalZones = [.. new PerformanceCounterCategory("Thermal Zone Information").GetInstanceNames()
                .Select(name => new PerformanceCounter("Thermal Zone Information", "Temperature", name, readOnly: true))];
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _thermalZones = [];
        }
    }

    private NetworkSample SampleNetwork(TimeSpan elapsed)
    {
        var nic = SelectInterface();
        if (nic is null)
        {
            _previousNetwork = null;
            _previousInterface = string.Empty;
            _wifi.Clear();
            return new NetworkSample(false, "Network", "Disconnected", string.Empty, string.Empty, null, null);
        }

        var wifi = nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
        var ssid = string.Empty;
        if (wifi)
        {
            _wifiMonitor ??= new WifiConnectionMonitor();
            ssid = _wifi.Get(nic.Id, nic.Name, _wifiMonitor.Version);
        }
        else
        {
            _wifi.Clear();
        }

        (long Received, long Sent)? counters = null;
        try
        {
            var statistics = nic.GetIPStatistics();
            counters = (statistics.BytesReceived, statistics.BytesSent);
        }
        catch (NetworkInformationException)
        {
        }

        var sameInterface = nic.Id == _previousInterface;
        var download = sameInterface ? Rates.PerSecond(_previousNetwork?.Received, counters?.Received, elapsed) : null;
        var upload = sameInterface ? Rates.PerSecond(_previousNetwork?.Sent, counters?.Sent, elapsed) : null;
        var receivedDelta = sameInterface ? Delta(_previousNetwork?.Received, counters?.Received) : null;
        var sentDelta = sameInterface ? Delta(_previousNetwork?.Sent, counters?.Sent) : null;
        _previousNetwork = counters;
        _previousInterface = nic.Id;

        var kind = nic.NetworkInterfaceType switch
        {
            NetworkInterfaceType.Wireless80211 => "Wi-Fi",
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
            _ => "Network",
        };
        var name = wifi && ssid.Length > 0 ? ssid : nic.Name;
        return new NetworkSample(true, kind, name, nic.Description, AddressOf(nic), download, upload)
        {
            ReceivedDelta = receivedDelta,
            SentDelta = sentDelta,
        };
    }

    private static long? Delta(long? previous, long? current) =>
        previous is { } before && current is { } now && now >= before ? now - before : null;

    /// <summary>Uses the kernel's best route to a public address (no packets are sent), like `ip route get`.</summary>
    private static NetworkInterface? SelectInterface()
    {
        NetworkInterface[] all;
        try
        {
            all = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return null;
        }

        var candidates = all.Where(n => n.OperationalStatus == OperationalStatus.Up
                                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();

        if (GetBestInterface(0x01010101, out var bestIndex) == 0)
        {
            var best = candidates.FirstOrDefault(n => IndexOf(n) == bestIndex);
            if (best is not null)
            {
                return best;
            }
        }

        return candidates.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any)));
    }

    private static int? IndexOf(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties().GetIPv4Properties()?.Index;
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    private static string AddressOf(NetworkInterface nic)
    {
        var addresses = nic.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToList();
        var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                      ?? addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal);
        return address?.ToString() ?? string.Empty;
    }

    private static string ReadWifi(string interfaceName)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                Trace.TraceWarning("Wi-Fi connection details unavailable: netsh did not start.");
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(2000) || !output.Wait(500))
            {
                process.Kill();
                Trace.TraceWarning("Wi-Fi connection details unavailable: netsh timed out.");
                return string.Empty;
            }

            if (process.ExitCode != 0)
            {
                Trace.TraceWarning("Wi-Fi connection details unavailable: netsh exited with code {0}.", process.ExitCode);
                return string.Empty;
            }

            // netsh prints one block per wireless adapter, each starting with "Name".
            var blocks = BlockSplit().Split(output.Result);
            var block = blocks.FirstOrDefault(b => b.Contains(interfaceName, StringComparison.OrdinalIgnoreCase)) ?? output.Result;
            var ssid = SsidLine().Match(block);
            return ssid.Success ? ssid.Groups[1].Value.Trim() : string.Empty;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("Wi-Fi connection details unavailable: {0}", ex.Message);
            return string.Empty;
        }
    }

    [GeneratedRegex(@"(?m)^\s*Name\s*:", RegexOptions.CultureInvariant)]
    private static partial Regex BlockSplit();

    [GeneratedRegex(@"(?m)^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SsidLine();

    private void DisposeSensors()
    {
        _diskRead?.Dispose();
        _diskWrite?.Dispose();
        foreach (var zone in _thermalZones)
        {
            zone.Dispose();
        }

        _thermalZones = [];
    }

    public void Dispose()
    {
        _wifiMonitor?.Dispose();
        DisposeSensors();
    }
}
