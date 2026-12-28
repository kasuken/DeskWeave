using System.Text;

namespace DeskWeave.Core.DevServers;

/// <summary>A TCP listener. <see cref="Exposed"/> is true unless it only accepts loopback connections.</summary>
public sealed record ListeningPort(int ProcessId, int Port, bool Exposed);

/// <summary>A non-listening TCP connection whose local port is <see cref="LocalPort"/>.</summary>
public sealed record PortActivity(int ProcessId, int LocalPort);

/// <summary>
/// What Windows reports about a listening process. The command line is only used to infer a project name; it is
/// never displayed, logged or stored.
/// </summary>
public sealed record ServerProcess(
    int ProcessId,
    string Name,
    string? ExecutablePath,
    string? CommandLine,
    DateTimeOffset? StartedAt)
{
    // Keeps the command line and path out of ToString, so they cannot reach a log or exception message by accident.
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ProcessId = ").Append(ProcessId).Append(", Name = ").Append(Name)
            .Append(", StartedAt = ").Append(StartedAt);
        return true;
    }
}

public sealed record DevServer(
    int ProcessId,
    string Project,
    string Runtime,
    IReadOnlyList<int> Ports,
    bool Exposed,
    DateTimeOffset? StartedAt,
    TimeSpan IdleFor,
    bool Idle);

public static class DevServerInference
{
    public const int MaximumProjectLength = 48;

    private static readonly Dictionary<string, string> Runtimes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["node"] = "Node.js",
        ["bun"] = "Bun",
        ["deno"] = "Deno",
        ["python"] = "Python",
        ["python3"] = "Python",
        ["pythonw"] = "Python",
        ["dotnet"] = ".NET",
        ["java"] = "Java",
        ["javaw"] = "Java",
        ["ruby"] = "Ruby",
        ["php"] = "PHP",
        ["php-cgi"] = "PHP",
        ["go"] = "Go",
        ["hugo"] = "Hugo",
        ["caddy"] = "Caddy",
        ["nginx"] = "nginx",
        ["httpd"] = "Apache",
        ["func"] = "Azure Functions",
        ["daprd"] = "Dapr",
        ["ollama"] = "Ollama",
        ["com.docker.backend"] = "Docker",
        ["wslrelay"] = "WSL",
        ["postgres"] = "PostgreSQL",
        ["mysqld"] = "MySQL",
        ["mongod"] = "MongoDB",
        ["redis-server"] = "Redis",
        ["memurai"] = "Redis",
    };

    /// <summary>Services whose name is more useful than any path they run from.</summary>
    private static readonly HashSet<string> Services = new(StringComparer.Ordinal)
    {
        "Docker", "WSL", "Ollama", "PostgreSQL", "MySQL", "MongoDB", "Redis", "nginx", "Apache", "Caddy", "Dapr",
    };

    private static readonly string[] ScriptExtensions =
        [".js", ".mjs", ".cjs", ".ts", ".mts", ".py", ".rb", ".php", ".dll", ".jar"];

    /// <summary>The runtime label for a development server process, or null when the process is not one.</summary>
    public static string? Runtime(string processName, string? executablePath)
    {
        ArgumentNullException.ThrowIfNull(processName);
        if (Runtimes.TryGetValue(processName, out var runtime))
        {
            return runtime;
        }

        if (executablePath is null)
        {
            return null;
        }

        var path = Normalize(executablePath);
        if (path.Contains(@"\bin\debug\net", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\bin\release\net", StringComparison.OrdinalIgnoreCase))
        {
            return ".NET";
        }

        if (path.Contains(@"\target\debug\", StringComparison.OrdinalIgnoreCase)
            || path.Contains(@"\target\release\", StringComparison.OrdinalIgnoreCase))
        {
            return "Rust";
        }

        if (path.Contains(@"\go-build", StringComparison.OrdinalIgnoreCase))
        {
            return "Go";
        }

        return path.Contains(@"\bin\debug\", StringComparison.OrdinalIgnoreCase)
               || path.Contains(@"\bin\release\", StringComparison.OrdinalIgnoreCase)
            ? "Local build"
            : null;
    }

    /// <summary>
    /// A short project name from well-known folder layouts (node_modules, bin\Debug, target\debug, .venv), a script
    /// argument or <c>-m module</c>, falling back to the process name. Never returns other command-line arguments.
    /// </summary>
    public static string Project(ServerProcess process, string runtime)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (Services.Contains(runtime))
        {
            return runtime;
        }

        var tokens = Tokenize(process.CommandLine);
        var paths = new List<string>();
        if (process.ExecutablePath is { } executable) paths.Add(executable);
        paths.AddRange(tokens.Where(IsAbsolutePath));
        foreach (var path in paths)
        {
            if (FromLayout(path) is { } name)
            {
                return Clean(name, process.Name);
            }
        }

        for (var index = 1; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (token == "-m" && index + 1 < tokens.Count)
            {
                return Clean(tokens[index + 1], process.Name);
            }

            if (token.StartsWith('-'))
            {
                continue;
            }

            if (ScriptExtensions.Any(extension => token.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                var segments = Normalize(token).Split('\\', StringSplitOptions.RemoveEmptyEntries);
                var folder = IsAbsolutePath(token) && segments.Length >= 3 ? segments[^2] : null;
                return Clean(folder ?? segments.LastOrDefault(), process.Name);
            }
        }

        return Clean(process.Name, process.Name);
    }

    private static List<string> Tokenize(string? commandLine)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return tokens;
        }

        var current = new StringBuilder();
        var quoted = false;
        foreach (var character in commandLine)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(character);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static string? FromLayout(string path)
    {
        var segments = Normalize(path).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var index = 1; index < segments.Length; index++)
        {
            var segment = segments[index];
            if (segment.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
            {
                // Global installs live under AppData (npm, pnpm, yarn); name the package instead of the tool folder.
                var global = segments.Take(index).Any(s => s.Equals("AppData", StringComparison.OrdinalIgnoreCase));
                if (!global)
                {
                    return segments[index - 1];
                }

                if (index + 1 < segments.Length)
                {
                    var package = segments[index + 1];
                    return package.StartsWith('@') && index + 2 < segments.Length ? $"{package}/{segments[index + 2]}" : package;
                }

                return null;
            }

            var next = index + 1 < segments.Length ? segments[index + 1] : string.Empty;
            if ((segment.Equals("bin", StringComparison.OrdinalIgnoreCase) || segment.Equals("target", StringComparison.OrdinalIgnoreCase))
                && (next.Equals("Debug", StringComparison.OrdinalIgnoreCase) || next.Equals("Release", StringComparison.OrdinalIgnoreCase)))
            {
                return segments[index - 1];
            }

            if (segment.Equals(".venv", StringComparison.OrdinalIgnoreCase) || segment.Equals("venv", StringComparison.OrdinalIgnoreCase))
            {
                return segments[index - 1];
            }
        }

        return null;
    }

    private static bool IsAbsolutePath(string token) =>
        token.Length > 3 && char.IsAsciiLetter(token[0]) && token[1] == ':' && token[2] is '\\' or '/'
        || token.StartsWith(@"\\", StringComparison.Ordinal);

    private static string Normalize(string path) => path.Replace('/', '\\');

    private static string Clean(string? name, string fallback)
    {
        var value = name?.Trim() ?? string.Empty;
        if (value.Length == 0 || value.EndsWith(':'))
        {
            value = fallback;
        }

        return value.Length > MaximumProjectLength ? value[..(MaximumProjectLength - 1)] + "…" : value;
    }
}

/// <summary>
/// Follows development servers between samples. A server is idle when none of its listening ports has had a
/// connection for <see cref="IdleAfter"/>; a server first seen by DeskWeave counts from that moment. Not thread-safe.
/// </summary>
public sealed class DevServerTracker
{
    public const int MinimumPort = 1024;
    public const int MaximumPort = 49151;
    public static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(30);

    private readonly Dictionary<int, State> _states = [];

    public IReadOnlyList<DevServer> Update(
        DateTimeOffset now,
        IReadOnlyCollection<ListeningPort> listeners,
        IReadOnlyCollection<PortActivity> activity,
        IReadOnlyDictionary<int, ServerProcess> processes)
    {
        ArgumentNullException.ThrowIfNull(listeners);
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentNullException.ThrowIfNull(processes);

        var active = activity.Select(a => (a.ProcessId, a.LocalPort)).ToHashSet();
        var servers = new List<DevServer>();
        var live = new HashSet<int>();
        foreach (var group in listeners.Where(l => l.ProcessId > 4 && l.Port is >= MinimumPort and <= MaximumPort)
                     .GroupBy(l => l.ProcessId))
        {
            if (!processes.TryGetValue(group.Key, out var process)
                || DevServerInference.Runtime(process.Name, process.ExecutablePath) is not { } runtime)
            {
                continue;
            }

            live.Add(group.Key);
            if (!_states.TryGetValue(group.Key, out var state) || state.Name != process.Name || state.StartedAt != process.StartedAt)
            {
                _states[group.Key] = state = new State(process.Name, process.StartedAt, now,
                    DevServerInference.Project(process, runtime));
            }

            var ports = group.Select(l => l.Port).Distinct().Order().ToArray();
            if (ports.Any(port => active.Contains((group.Key, port))))
            {
                state.LastActivity = now;
            }

            var idleFor = now - (state.LastActivity ?? state.FirstSeen);
            if (idleFor < TimeSpan.Zero) idleFor = TimeSpan.Zero;
            servers.Add(new DevServer(group.Key, state.Project, runtime, ports, group.Any(l => l.Exposed), process.StartedAt,
                idleFor, idleFor >= IdleAfter));
        }

        foreach (var processId in _states.Keys.Where(id => !live.Contains(id)).ToArray())
        {
            _states.Remove(processId);
        }

        return servers.OrderBy(server => server.Idle).ThenBy(server => server.Ports[0]).ToArray();
    }

    private sealed class State(string name, DateTimeOffset? startedAt, DateTimeOffset firstSeen, string project)
    {
        public string Name { get; } = name;
        public DateTimeOffset? StartedAt { get; } = startedAt;
        public DateTimeOffset FirstSeen { get; } = firstSeen;
        public string Project { get; } = project;
        public DateTimeOffset? LastActivity { get; set; }
    }
}
