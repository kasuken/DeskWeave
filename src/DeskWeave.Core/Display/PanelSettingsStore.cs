using System.Text.Json;

namespace DeskWeave.Core.Display;

/// <summary>Panels that can be hidden from the tray. Every panel is shown until the user hides it.</summary>
public static class Panels
{
    public const string Insights = "insights";
    public const string DevServers = "dev-servers";
    public const string ActivityHistory = "activity-history";

    public static readonly IReadOnlyList<string> Optional = [Insights, DevServers, ActivityHistory];
}

public sealed record PanelSettings(IReadOnlySet<string> Hidden, string? Warning);

/// <summary>Persists which optional panels are hidden, independently of the monitor and status settings.</summary>
public sealed class PanelSettingsStore(string file)
{
    public PanelSettings Load()
    {
        var defaults = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(file))
            {
                return new(defaults, null);
            }

            if (new FileInfo(file).Length > 16_384)
            {
                return new(defaults, "Panel settings are too large; all panels are shown.");
            }

            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
            if (settings?.Hidden is null || settings.Hidden.Any(id => !Panels.Optional.Contains(id, StringComparer.Ordinal)))
            {
                return new(defaults, "Panel settings are invalid; all panels are shown.");
            }

            return new(settings.Hidden.ToHashSet(StringComparer.Ordinal), null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return new(defaults, "Panel settings could not be read; all panels are shown.");
        }
    }

    public void Save(IEnumerable<string> hidden)
    {
        var selected = hidden.ToHashSet(StringComparer.Ordinal);
        if (selected.Any(id => !Panels.Optional.Contains(id, StringComparer.Ordinal)))
        {
            throw new ArgumentException("Unknown panel.", nameof(hidden));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(new Settings(
            Panels.Optional.Where(selected.Contains).ToArray())));
        File.Move(temporary, file, overwrite: true);
    }

    private sealed record Settings(string[] Hidden);
}
