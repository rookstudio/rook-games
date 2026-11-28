using FluentAssertions;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaLayoutTests
{
    [Fact]
    public void UsesTheTModLoaderSaveDirectoryOnLinux()
    {
        var layout = TerrariaLayout.Discover(
            home: "/home/player", xdgDataHome: "/data", documents: null);

        layout.DataRoot.Should().Be("/data/Terraria");
        layout.TModLoaderRoot.Should().Be("/data/Terraria/tModLoader");
        layout.Mods.Should().Be("/data/Terraria/tModLoader/Mods");
        layout.EnabledFile.Should().Be("/data/Terraria/tModLoader/Mods/enabled.json");
    }

    [Fact]
    public void BuildsTheSameShapeFromAnExplicitDataRoot()
    {
        var layout = TerrariaLayout.FromDataRoot("/tmp/terraria");

        layout.TModLoaderRoot.Should().Be("/tmp/terraria/tModLoader");
        layout.EnabledFile.Should().EndWith("Mods/enabled.json");
    }
}
