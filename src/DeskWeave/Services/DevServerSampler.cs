using System.Buffers.Binary;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using DeskWeave.Core.DevServers;
using static DeskWeave.Interop.NativeMethods;

namespace DeskWeave.Services;

public sealed record DevServerSample(
    IReadOnlyList<ListeningPort> Listeners,
    IReadOnlyList<PortActivity> Activity,
    IReadOnlyDictionary<int, ServerProcess> Processes);

/// <summary>
/// Reads TCP listeners and connections with their owning process IDs (no administrator access needed), and resolves
/// each new listening process once through WMI. Command lines stay in memory only, to infer a project name.
/// Not thread-safe: call <see cref="Sample"/> from a single background loop.
/// </summary>
public sealed class DevServerSampler
{
    private const uint ListenState = 2;
    private const int Ipv4RowSize = 24;
    private const int Ipv6RowSize = 56;

    private readonly Dictionary<int, ServerProcess> _processes = [];

    /// <summary>Listening process IDs that could not be resolved, so they are not queried again while they listen.</summary>
    private readonly HashSet<int> _unresolved = [];

    public DevServerSample Sample()
    {
        var listeners = new List<ListeningPort>();
        var activity = new List<PortActivity>();
        ReadTable(AF_INET, listeners, activity);
        ReadTable(AF_INET6, listeners, activity);

        var candidates = listeners
            .Where(l => l.ProcessId > 4 && l.Port is >= DevServerTracker.MinimumPort and <= DevServerTracker.MaximumPort)
            .Select(l => l.ProcessId).ToHashSet();
        foreach (var processId in _processes.Keys.Where(id => !candidates.Contains(id)).ToArray())
        {
            _processes.Remove(processId);
        }

        _unresolved.IntersectWith(candidates);
        var missing = candidates.Where(id => !_processes.ContainsKey(id) && !_unresolved.Contains(id)).ToArray();
        if (missing.Length > 0)
        {
            _unresolved.UnionWith(missing);
            foreach (var process in Resolve(missing))
            {
                _processes[process.ProcessId] = process;
                _unresolved.Remove(process.ProcessId);
            }
        }

        return new DevServerSample(listeners, activity, new Dictionary<int, ServerProcess>(_processes));
    }

    /// <summary>Parses a MIB_TCPTABLE_OWNER_PID (IPv4) or MIB_TCP6TABLE_OWNER_PID (IPv6) buffer.</summary>
    internal static void ParseTable(ReadOnlySpan<byte> table, bool ipv6, List<ListeningPort> listeners, List<PortActivity> activity)
    {
        if (table.Length < 4)
        {
            return;
        }

        var rowSize = ipv6 ? Ipv6RowSize : Ipv4RowSize;
        var count = BinaryPrimitives.ReadUInt32LittleEndian(table);
        for (var index = 0; index < count; index++)
        {
            var offset = 4 + index * rowSize;
            if (offset + rowSize > table.Length)
            {
                break;
            }

            var row = table.Slice(offset, rowSize);
            uint state, rawPort;
            int processId;
            bool loopback;
            if (ipv6)
            {
                var address = row[..16];
                loopback = address[..15].IndexOfAnyExcept((byte)0) < 0 && address[15] == 1
                           || address[..10].IndexOfAnyExcept((byte)0) < 0 && address[10] == 0xFF && address[11] == 0xFF
                           && address[12] == 127;
                rawPort = BinaryPrimitives.ReadUInt32LittleEndian(row[20..]);
                state = BinaryPrimitives.ReadUInt32LittleEndian(row[48..]);
                processId = BinaryPrimitives.ReadInt32LittleEndian(row[52..]);
            }
            else
            {
                state = BinaryPrimitives.ReadUInt32LittleEndian(row);
                loopback = row[4] == 127;
                rawPort = BinaryPrimitives.ReadUInt32LittleEndian(row[8..]);
                processId = BinaryPrimitives.ReadInt32LittleEndian(row[20..]);
            }

            // The port occupies the low 16 bits in network byte order.
            var port = (int)(((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF));
            if (state == ListenState)
            {
                listeners.Add(new ListeningPort(processId, port, !loopback));
            }
            else
            {
                activity.Add(new PortActivity(processId, port));
            }
        }
    }

    private static void ReadTable(int family, List<ListeningPort> listeners, List<PortActivity> activity)
    {
        uint size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TCP_TABLE_OWNER_PID_ALL, 0);
        for (var attempt = 0; attempt < 3 && result == ERROR_INSUFFICIENT_BUFFER; attempt++)
        {
            // Connections can appear between the size query and the read; leave some headroom.
            size += 4096;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                result = GetExtendedTcpTable(buffer, ref size, false, family, TCP_TABLE_OWNER_PID_ALL, 0);
                if (result == NO_ERROR)
                {
                    unsafe
                    {
                        ParseTable(new ReadOnlySpan<byte>((void*)buffer, (int)size), family == AF_INET6, listeners, activity);
                    }

                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        if (result != NO_ERROR)
        {
            Trace.TraceWarning("TCP table unavailable for address family {0}: error {1}", family, result);
        }
    }

    private static IEnumerable<ServerProcess> Resolve(IReadOnlyList<int> processIds)
    {
        var resolved = new Dictionary<int, ServerProcess>();
        try
        {
            var filter = string.Join(" OR ", processIds.Select(id => $"ProcessId = {id}"));
            using var search = new ManagementObjectSearcher(@"root\cimv2",
                $"SELECT ProcessId, Name, ExecutablePath, CommandLine, CreationDate FROM Win32_Process WHERE {filter}",
                new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(3) });
            using var results = search.Get();
            foreach (var result in results)
            {
                using (result)
                {
                    if (result["ProcessId"] is not uint id || result["Name"] is not string name)
                    {
                        continue;
                    }

                    // The command line is only kept for recognized runtimes, where it can name the project.
                    var processName = Path.GetFileNameWithoutExtension(name);
                    var executable = result["ExecutablePath"] as string;
                    var commandLine = DevServerInference.Runtime(processName, executable) is null
                        ? null
                        : result["CommandLine"] as string;
                    resolved[(int)id] = new ServerProcess((int)id, processName, executable, commandLine,
                        ParseCreationDate(result["CreationDate"] as string));
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Listening process details unavailable: {0}", ex.Message);
        }

        foreach (var processId in processIds)
        {
            if (resolved.TryGetValue(processId, out var process))
            {
                yield return process;
            }
            else if (ProcessName(processId) is { } name)
            {
                // Without WMI, the process name is still enough to recognize well-known runtimes.
                yield return new ServerProcess(processId, name, null, null, null);
            }
        }
    }

    private static DateTimeOffset? ParseCreationDate(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(value));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Null when the process exited after the TCP table was read.</summary>
    private static string? ProcessName(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
