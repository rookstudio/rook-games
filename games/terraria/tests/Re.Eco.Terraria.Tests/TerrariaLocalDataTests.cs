using System.Text.Json;
using FluentAssertions;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaLocalDataTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-local", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void ListsWorldsAndPlayersWithoutParsingThem()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(Path.Combine(layout.DataRoot, "Worlds"));
        Directory.CreateDirectory(Path.Combine(layout.DataRoot, "Players"));
        File.WriteAllText(Path.Combine(layout.DataRoot, "Worlds", "Main.wld"), "world");
        File.WriteAllText(Path.Combine(layout.DataRoot, "Players", "Alex.plr"), "player");

        TerrariaLocalData.Worlds(layout).Should().ContainSingle()
            .Which.Name.Should().Be("Main");
        TerrariaLocalData.Players(layout).Should().ContainSingle()
            .Which.Name.Should().Be("Alex");
    }

    [Fact]
    public void RenameAndDeleteStayInsideTheSaveDirectories()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(Path.Combine(layout.DataRoot, "Worlds"));
        Directory.CreateDirectory(Path.Combine(layout.DataRoot, "Players"));
        var world = Path.Combine(layout.DataRoot, "Worlds", "Main.wld");
        var player = Path.Combine(layout.DataRoot, "Players", "Alex.plr");
        File.WriteAllText(world, "world");
        File.WriteAllText(player, "player");

        var renamed = TerrariaLocalData.Rename(layout, "world", "Main", "NewMain");
        renamed.Path.Should().Be(Path.Combine(layout.DataRoot, "Worlds", "NewMain.wld"));
        File.Exists(world).Should().BeFalse();

        var act = () => TerrariaLocalData.Rename(layout, "world", "NewMain", "../escape");
        act.Should().Throw<InvalidOperationException>();

        TerrariaLocalData.Delete(layout, "player", "Alex");
        File.Exists(player).Should().BeFalse();
    }

    [Fact]
    public async Task ExportAndImportRoundTripOnlyInstalledMods()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        await File.WriteAllTextAsync(Path.Combine(layout.Mods, "Installed.tmod"), "TMOD\n1.0\n");
        var mods = new[]
        {
            new TerrariaMod("Installed", "Installed", "1.0", true, "local", null,
                Path.Combine(layout.Mods, "Installed.tmod")),
            new TerrariaMod("Disabled", "Disabled", "1.0", false, "local", null,
                Path.Combine(layout.Mods, "Disabled.tmod")),
        };
        var target = Path.Combine(_root, "pack.tmodpack");

        var pack = await TerrariaLocalData.ExportAsync(layout, mods, target, default);
        pack.Mods.Should().ContainSingle().Which.Name.Should().Be("Installed");
        File.Exists(target).Should().BeTrue();

        var imported = await TerrariaLocalData.ImportAsync(layout, target, default);
        imported.Enabled.Should().Equal("Installed");
        imported.Missing.Should().BeEmpty();
        JsonSerializer.Deserialize<string[]>(
            await File.ReadAllTextAsync(layout.EnabledFile))!.Should().Contain("Installed");
    }

    [Fact]
    public async Task MissingModpackEntriesAreReportedNotEnabled()
    {
        var layout = TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));
        Directory.CreateDirectory(layout.Mods);
        var target = Path.Combine(_root, "pack.tmodpack");
        await TerrariaLocalData.ExportAsync(
            layout,
            [new TerrariaMod("Gone", "Gone", "1.0", true, "workshop", 42, "Gone.tmod")],
            target,
            default);

        var imported = await TerrariaLocalData.ImportAsync(layout, target, default);

        imported.Enabled.Should().BeEmpty();
        imported.Missing.Should().Equal("Gone");
    }

    [Fact]
    public async Task LogTailReadsTheNewestBoundedLog()
    {
        var install = Path.Combine(_root, "tModLoader");
        var logs = Path.Combine(install, "tModLoader-Logs");
        Directory.CreateDirectory(logs);
        await File.WriteAllTextAsync(Path.Combine(logs, "client.log"), "one\ntwo\nthree\n");

        var tail = await TerrariaLocalData.LogTailAsync(
            TerrariaLayout.FromDataRoot(Path.Combine(_root, "save")),
            install,
            2,
            default);

        tail.Should().Equal("two", "three");
    }
}
