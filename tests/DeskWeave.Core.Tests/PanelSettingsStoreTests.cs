using DeskWeave.Core.Display;

namespace DeskWeave.Core.Tests;

public sealed class PanelSettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "DeskWeaveTests", Guid.NewGuid().ToString("N"));

    private string File => Path.Combine(_folder, "panel-settings.json");

    [Fact]
    public void Load_NothingSaved_ShowsEveryPanel()
    {
        var settings = new PanelSettingsStore(File).Load();

        Assert.Empty(settings.Hidden);
        Assert.Null(settings.Warning);
    }

    [Fact]
    public void Save_HiddenPanels_SurviveARestart()
    {
        new PanelSettingsStore(File).Save([Panels.DevServers, Panels.ActivityHistory]);

        var settings = new PanelSettingsStore(File).Load();

        Assert.Equal([Panels.ActivityHistory, Panels.DevServers], settings.Hidden.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("""{"Hidden":["clock"]}""")]
    [InlineData("not json")]
    public void Load_InvalidFile_ShowsEveryPanelWithAWarning(string content)
    {
        Directory.CreateDirectory(_folder);
        System.IO.File.WriteAllText(File, content);

        var settings = new PanelSettingsStore(File).Load();

        Assert.Empty(settings.Hidden);
        Assert.NotNull(settings.Warning);
    }

    [Fact]
    public void Save_UnknownPanel_Throws() =>
        Assert.Throws<ArgumentException>(() => new PanelSettingsStore(File).Save(["clock"]));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }
}
