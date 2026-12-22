using FluentAssertions;
using Re.Eco.HoYo;

namespace Re.Module.Genshin.Tests;

public sealed class GenshinGameTests
{
    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalGenshinFacts()
    {
        var game = GenshinGame.Descriptor;

        game.EcosystemId.Should().Be("eco:genshin");
        game.ModuleId.Should().Be("genshin");
        game.DisplayName.Should().Be("Genshin Impact");
        game.BranchBiz.Should().Be("hk4e_global");
        game.BranchGameId.Should().Be("gopR6Cufr3");
        game.LauncherId.Should().Be("VYTpXlbWo8");
        game.Region.Should().Be("global");
        game.ExecutableName.Should().Be("GenshinImpact.exe");
        game.DataDirectoryName.Should().Be("GenshinImpact_Data");
        game.ConfigFileName.Should().Be("config.ini");
        game.GameDirectoryVariable.Should().Be("RL_GENSHIN_DIR");
        game.ScreenshotDirectoryName.Should().Be("ScreenShot");
        game.LogDirectorySegments.Should().Equal(
            "AppData", "LocalLow", "miHoYo", "Genshin Impact");
        game.LogFileNames.Should().Equal("output_log.txt");
        game.CrashFilePrefix.Should().Be("mihoyocrash");
        game.InstanceId.Should().Be("install");
        game.UpdateCommand.Should().Be("rl genshin update open --allow-launch");
    }

    [Fact]
    public void DescriptorNeverInventsSteamOrAppInfo()
    {
        var game = GenshinGame.Descriptor;

        game.AppInfoFileName.Should().BeNull();
        game.SteamAppId.Should().BeNull();
        game.SteamRegistryKey.Should().BeNull();
        game.SteamRunUrl.Should().BeNull();
    }

    [Fact]
    public void ProbeLayoutRequiresTheClientDataFolderAndVersionDocument()
    {
        var layout = GenshinGame.Descriptor.ProbeLayout;

        layout.Executable.Should().Be("GenshinImpact.exe");
        layout.MinimumExecutableBytes.Should().Be(64 * 1024 + 1);
        layout.Directories.Should().Contain("GenshinImpact_Data");
        layout.Files.Should().Contain("config.ini");
    }

    [Fact]
    public void UserDataAndDefaultRootsAreGenshinSpecific()
    {
        var game = GenshinGame.Descriptor;

        game.UserDataRoot("/home/user/.local/share")
            .Should().Be(Path.Combine("/home/user/.local/share", "Low", "miHoYo", "Genshin Impact"));
        game.DefaultRoots("/programs")
            .Should().Contain(Path.Combine("/programs", "HoYoPlay", "games", "Genshin Impact game"));
    }
}
