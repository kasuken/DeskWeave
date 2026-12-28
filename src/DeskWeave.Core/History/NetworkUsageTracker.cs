using System.Text.Json;

namespace DeskWeave.Core.History;

/// <summary>Bytes received and sent on the active network connection during one local calendar day.</summary>
public sealed record NetworkUsageDay(DateOnly Day, long Received, long Sent);

/// <summary>
/// Accumulates byte counts observed while DeskWeave runs into a total for the current local day, persisted so that
/// restarts on the same day continue the total. Traffic while DeskWeave is not running is not counted.
/// </summary>
public sealed class NetworkUsageTracker(string? file, TimeZoneInfo? zone = null)
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(1);

    private readonly Lock _gate = new();
    private NetworkUsageDay? _today;
    private DateTimeOffset? _savedAt;
    private bool _dirty;

    public NetworkUsageDay Load(DateTimeOffset now)
    {
        var day = LocalDay(now);
        var saved = Read();
        lock (_gate)
        {
            _today = saved is { Received: >= 0, Sent: >= 0 } && saved.Day == day ? saved : new NetworkUsageDay(day, 0, 0);
            _savedAt = now;
            return _today;
        }
    }

    /// <summary>A missing, oversized or unreadable file starts today's total at zero.</summary>
    private NetworkUsageDay? Read()
    {
        try
        {
            return file is not null && File.Exists(file) && new FileInfo(file).Length <= 4_096
                ? JsonSerializer.Deserialize<NetworkUsageDay>(File.ReadAllText(file))
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Adds the bytes transferred since the previous sample; unknown or negative deltas are ignored.</summary>
    public NetworkUsageDay Add(DateTimeOffset now, long? received, long? sent)
    {
        var day = LocalDay(now);
        lock (_gate)
        {
            var today = _today is { } current && current.Day == day ? current : new NetworkUsageDay(day, 0, 0);
            var addReceived = received is > 0 ? received.Value : 0;
            var addSent = sent is > 0 ? sent.Value : 0;
            if (!ReferenceEquals(today, _today) || addReceived > 0 || addSent > 0)
            {
                today = today with { Received = today.Received + addReceived, Sent = today.Sent + addSent };
                _dirty = true;
            }

            _today = today;
            return today;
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

    public void Save()
    {
        NetworkUsageDay? today;
        lock (_gate)
        {
            today = _today;
            _dirty = false;
        }

        if (file is null || today is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(today));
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

    /// <summary>The zone is resolved on every call, so a change of the Windows time zone applies without a restart.</summary>
    private DateOnly LocalDay(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone ?? TimeZoneInfo.Local).DateTime);
}
