using DeskWeave.Core.DevServers;

namespace DeskWeave.Core.Tests;

public class DevServerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("node", null, "Node.js")]
    [InlineData("python", @"C:\Python313\python.exe", "Python")]
    [InlineData("Api", @"C:\src\Api\bin\Debug\net10.0\Api.exe", ".NET")]
    [InlineData("server", @"C:\src\svc\target\debug\server.exe", "Rust")]
    [InlineData("main", @"C:\Users\me\AppData\Local\Temp\go-build123\b001\exe\main.exe", "Go")]
    [InlineData("StreamDeck", @"C:\Program Files\Elgato\StreamDeck\StreamDeck.exe", null)]
    [InlineData("svchost", @"C:\Windows\System32\svchost.exe", null)]
    public void Runtime_ClassifiesDevelopmentProcessesOnly(string name, string? path, string? expected) =>
        Assert.Equal(expected, DevServerInference.Runtime(name, path));

    [Theory]
    [InlineData("node", @"C:\Program Files\nodejs\node.exe",
        @"""C:\Program Files\nodejs\node.exe"" C:\src\shop\node_modules\vite\bin\vite.js --port 5173", "shop")]
    [InlineData("node", @"C:\Program Files\nodejs\node.exe",
        @"node C:\Users\me\AppData\Roaming\npm\node_modules\http-server\bin\http-server -p 8080", "http-server")]
    [InlineData("python", @"C:\src\api\.venv\Scripts\python.exe",
        @"C:\src\api\.venv\Scripts\python.exe -m uvicorn main:app --reload", "api")]
    [InlineData("python", @"C:\Python313\python.exe", "python -m http.server 8000", "http.server")]
    [InlineData("python", @"C:\Python313\python.exe", "python manage.py runserver --settings=secret", "manage.py")]
    [InlineData("Api", @"C:\src\Api\bin\Debug\net10.0\Api.exe", @"""C:\src\Api\bin\Debug\net10.0\Api.exe"" --token abc", "Api")]
    [InlineData("node", null, @"node C:\work\blog\server.mjs --secret=x", "blog")]
    [InlineData("node", null, "node server.js --api-key=x", "server.js")]
    [InlineData("node", null, null, "node")]
    [InlineData("com.docker.backend", @"C:\Program Files\Docker\Docker\resources\com.docker.backend.exe", null, "Docker")]
    public void Project_InfersNameWithoutExposingArguments(string name, string? path, string? commandLine, string expected)
    {
        var process = new ServerProcess(10, name, path, commandLine, Start);

        Assert.Equal(expected, DevServerInference.Project(process, DevServerInference.Runtime(name, path)!));
    }

    [Fact]
    public void Update_MixedListeners_KeepsDevServersInTheRegisteredPortRange()
    {
        var tracker = new DevServerTracker();
        ListeningPort[] listeners =
        [
            new(100, 5173, Exposed: false),
            new(100, 24678, Exposed: true),
            new(100, 60000, Exposed: false),
            new(200, 28196, Exposed: false),
            new(300, 135, Exposed: true),
            new(400, 8000, Exposed: false),
        ];
        var processes = new Dictionary<int, ServerProcess>
        {
            [100] = new(100, "node", null, @"node C:\src\shop\node_modules\vite\bin\vite.js", Start.AddMinutes(-5)),
            [200] = new(200, "StreamDeck", @"C:\Program Files\Elgato\StreamDeck\StreamDeck.exe", null, null),
            [300] = new(300, "svchost", @"C:\Windows\System32\svchost.exe", null, null),
        };

        var server = Assert.Single(tracker.Update(Start, listeners, [], processes));

        Assert.Equal((100, "shop", "Node.js", true, Start.AddMinutes(-5), TimeSpan.Zero, false),
            (server.ProcessId, server.Project, server.Runtime, server.Exposed, server.StartedAt, server.IdleFor, server.Idle));
        Assert.Equal([5173, 24678], server.Ports);
    }

    [Fact]
    public void Update_NoConnectionsForThirtyMinutes_MarksIdleUntilActivityReturns()
    {
        var tracker = new DevServerTracker();
        ListeningPort[] listeners = [new(100, 5173, false), new(200, 8000, false)];
        var processes = new Dictionary<int, ServerProcess>
        {
            [100] = new(100, "node", null, "node vite.js", Start),
            [200] = new(200, "python", null, "python -m http.server", Start),
        };
        tracker.Update(Start, listeners, [], processes);

        var quiet = tracker.Update(Start.AddMinutes(31), listeners, [new(100, 5173)], processes);
        var busyAgain = tracker.Update(Start.AddMinutes(32), listeners, [new(200, 8000)], processes);

        Assert.Equal([("vite.js", false, TimeSpan.Zero), ("http.server", true, TimeSpan.FromMinutes(31))],
            quiet.Select(server => (server.Project, server.Idle, server.IdleFor)));
        Assert.Equal([("vite.js", false), ("http.server", false)], busyAgain.Select(server => (server.Project, server.Idle)));
    }

    [Fact]
    public void Update_ProcessIdReusedByANewProcess_StartsANewIdleTimer()
    {
        var tracker = new DevServerTracker();
        ListeningPort[] listeners = [new(100, 3000, false)];
        tracker.Update(Start, listeners, [], new Dictionary<int, ServerProcess> { [100] = new(100, "node", null, null, Start) });

        var restarted = tracker.Update(Start.AddHours(1), listeners, [],
            new Dictionary<int, ServerProcess> { [100] = new(100, "node", null, null, Start.AddMinutes(59)) });

        Assert.Equal(TimeSpan.Zero, Assert.Single(restarted).IdleFor);
    }

    [Fact]
    public void ServerProcess_ToString_LeavesOutTheCommandLineAndPath()
    {
        var process = new ServerProcess(100, "node", @"C:\Users\dev\node.exe", "node server.js --token=secret-value", Start);

        var text = process.ToString();

        Assert.Contains("node", text);
        Assert.DoesNotContain("secret-value", text);
        Assert.DoesNotContain(@"C:\Users\dev", text);
    }
}
