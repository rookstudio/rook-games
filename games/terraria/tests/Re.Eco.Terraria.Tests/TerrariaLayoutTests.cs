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
        layout.BetaKey.Should().BeNull();
    }

    [Fact]
    public void BuildsTheSameShapeFromAnExplicitDataRoot()
    {
        var layout = TerrariaLayout.FromDataRoot("/tmp/terraria");

        layout.TModLoaderRoot.Should().Be("/tmp/terraria/tModLoader");
        layout.EnabledFile.Should().EndWith("Mods/enabled.json");
    }

    [Theory]
    [InlineData("preview", "tModLoader-preview")]
    [InlineData("preview-v2026.1", "tModLoader-preview")]
    [InlineData("1.4.3-legacy", "tModLoader-1.4.3")]
    [InlineData("1.3-legacy", "ModLoader")]
    public void ResolvesKnownBetaBranchesToTheirExactSaveRoots(
        string betaKey,
        string directoryName)
    {
        var layout = TerrariaLayout.FromDataRoot("/tmp/terraria", betaKey);

        layout.DataRoot.Should().Be("/tmp/terraria");
        layout.TModLoaderRoot.Should().Be($"/tmp/terraria/{directoryName}");
        layout.Mods.Should().Be($"/tmp/terraria/{directoryName}/Mods");
        layout.EnabledFile.Should().Be($"/tmp/terraria/{directoryName}/Mods/enabled.json");
        layout.Worlds.Should().Be($"/tmp/terraria/{directoryName}/Worlds");
        layout.Players.Should().Be($"/tmp/terraria/{directoryName}/Players");
        layout.BetaKey.Should().Be(betaKey);
    }

    [Fact]
    public void DiscoverAppliesTheSelectedBetaBranch()
    {
        var layout = TerrariaLayout.Discover(
            home: "/home/player",
            xdgDataHome: "/data",
            documents: null,
            betaKey: "1.4.3-legacy");

        layout.DataRoot.Should().Be("/data/Terraria");
        layout.TModLoaderRoot.Should().Be("/data/Terraria/tModLoader-1.4.3");
        layout.EnabledFile.Should().Be("/data/Terraria/tModLoader-1.4.3/Mods/enabled.json");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MissingOrEmptyBetaKeyUsesTheStableRoot(string? betaKey)
    {
        var layout = TerrariaLayout.FromDataRoot("/tmp/terraria", betaKey);

        layout.TModLoaderRoot.Should().Be("/tmp/terraria/tModLoader");
        layout.BetaKey.Should().BeNull();
    }

    [Fact]
    public void UnknownBetaBranchIsRefusedInsteadOfGuessingStable()
    {
        var act = () => TerrariaLayout.FromDataRoot("/tmp/terraria", "nightly-experimental");

        act.Should().Throw<NotSupportedException>()
            .WithMessage("*nightly-experimental*refusing to guess a save root*");
    }
}
