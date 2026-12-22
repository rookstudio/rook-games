using FluentAssertions;
using Re.Eco.HoYo;

namespace Re.Module.Hsr.Tests;

public sealed class HsrGameTests
{
    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalHsrFacts()
    {
        var game = HsrGame.Descriptor;

        game.EcosystemId.Should().Be("eco:hsr");
        game.ModuleId.Should().Be("hsr");
        game.DisplayName.Should().Be("Honkai: Star Rail");
        game.BranchBiz.Should().Be("hkrpg_global");
        game.BranchGameId.Should().Be("4ziysqXOQ8");
        game.LauncherId.Should().Be("VYTpXlbWo8");
        game.Region.Should().Be("global");
        game.ExecutableName.Should().Be("StarRail.exe");
        game.DataDirectoryName.Should().Be("StarRail_Data");
        game.ConfigFileName.Should().Be("config.ini");
        game.GameDirectoryVariable.Should().Be("RL_HSR_DIR");
        game.ScreenshotDirectoryName.Should().Be("StarRail_Data/ScreenShots");
        game.LogDirectorySegments.Should().Equal(
            "AppData", "LocalLow", "COGNOSPHERE", "Star Rail");
        game.LogFileNames.Should().Equal("Player.log", "output_log.txt");
        game.InstanceId.Should().Be("install");
        game.UpdateCommand.Should().Be("rl hsr update open --allow-launch");
    }

    [Fact]
    public void DescriptorNeverInventsSteamOrAppInfo()
    {
        var game = HsrGame.Descriptor;

        game.AppInfoFileName.Should().BeNull();
        game.SteamAppId.Should().BeNull();
        game.SteamRegistryKey.Should().BeNull();
        game.SteamRunUrl.Should().BeNull();
    }

    [Fact]
    public void ProbeLayoutRequiresTheClientDataFolderAndVersionDocument()
    {
        var layout = HsrGame.Descriptor.ProbeLayout;

        layout.Executable.Should().Be("StarRail.exe");
        layout.MinimumExecutableBytes.Should().Be(64 * 1024 + 1);
        layout.Directories.Should().Contain("StarRail_Data");
        layout.Files.Should().Contain("config.ini");
    }

    [Fact]
    public void UserDataAndDefaultRootsAreHsrSpecific()
    {
        var game = HsrGame.Descriptor;

        game.UserDataRoot("/home/user/.local/share")
            .Should().Be(Path.Combine("/home/user/.local/share", "Low", "COGNOSPHERE", "Star Rail"));
        game.DefaultRoots("/programs")
            .Should().Contain(Path.Combine("/programs", "HoYoPlay", "games", "Star Rail Games"));
    }
}
