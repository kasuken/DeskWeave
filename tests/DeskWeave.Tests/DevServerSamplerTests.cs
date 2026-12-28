using System.Buffers.Binary;
using System.Net;
using DeskWeave.Core.DevServers;
using DeskWeave.Services;

namespace DeskWeave.Tests;

public class DevServerSamplerTests
{
    private const uint Listen = 2;
    private const uint Established = 5;

    [Fact]
    public void ParseTable_Ipv4_SeparatesListenersFromConnectionsAndDetectsLoopback()
    {
        var table = Table(24, 3);
        Ipv4Row(table, 0, Listen, "127.0.0.1", 5173, 100);
        Ipv4Row(table, 1, Listen, "0.0.0.0", 3000, 200);
        Ipv4Row(table, 2, Established, "127.0.0.1", 5173, 100);

        var (listeners, activity) = Parse(table, ipv6: false);

        Assert.Equal([new ListeningPort(100, 5173, false), new ListeningPort(200, 3000, true)], listeners);
        Assert.Equal([new PortActivity(100, 5173)], activity);
    }

    [Fact]
    public void ParseTable_Ipv6_TreatsLoopbackAndMappedLoopbackAsLocalOnly()
    {
        var table = Table(56, 3);
        Ipv6Row(table, 0, Listen, "::1", 8080, 300);
        Ipv6Row(table, 1, Listen, "::ffff:127.0.0.1", 8081, 301);
        Ipv6Row(table, 2, Listen, "::", 8082, 302);

        var (listeners, _) = Parse(table, ipv6: true);

        Assert.Equal(
            [new ListeningPort(300, 8080, false), new ListeningPort(301, 8081, false), new ListeningPort(302, 8082, true)],
            listeners);
    }

    [Fact]
    public void ParseTable_StopsAtTheEndOfATruncatedBuffer()
    {
        var table = Table(24, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(table, 5);
        Ipv4Row(table, 0, Listen, "0.0.0.0", 4000, 400);

        var (listeners, activity) = Parse(table, ipv6: false);

        Assert.Equal([new ListeningPort(400, 4000, true)], listeners);
        Assert.Empty(activity);
    }

    private static (List<ListeningPort> Listeners, List<PortActivity> Activity) Parse(byte[] table, bool ipv6)
    {
        var listeners = new List<ListeningPort>();
        var activity = new List<PortActivity>();
        DevServerSampler.ParseTable(table, ipv6, listeners, activity);
        return (listeners, activity);
    }

    private static byte[] Table(int rowSize, int rows)
    {
        var table = new byte[4 + rowSize * rows];
        BinaryPrimitives.WriteUInt32LittleEndian(table, (uint)rows);
        return table;
    }

    private static void Ipv4Row(byte[] table, int index, uint state, string address, int port, int processId)
    {
        var row = table.AsSpan(4 + index * 24, 24);
        BinaryPrimitives.WriteUInt32LittleEndian(row, state);
        IPAddress.Parse(address).GetAddressBytes().CopyTo(row[4..]);
        WritePort(row[8..], port);
        BinaryPrimitives.WriteInt32LittleEndian(row[20..], processId);
    }

    private static void Ipv6Row(byte[] table, int index, uint state, string address, int port, int processId)
    {
        var row = table.AsSpan(4 + index * 56, 56);
        IPAddress.Parse(address).GetAddressBytes().CopyTo(row);
        WritePort(row[20..], port);
        BinaryPrimitives.WriteUInt32LittleEndian(row[48..], state);
        BinaryPrimitives.WriteInt32LittleEndian(row[52..], processId);
    }

    /// <summary>Windows stores the port in network byte order in the low 16 bits of a DWORD.</summary>
    private static void WritePort(Span<byte> destination, int port)
    {
        destination[0] = (byte)(port >> 8);
        destination[1] = (byte)port;
    }
}
