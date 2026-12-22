using FluentAssertions;
using Re.Eco.HoYo;

namespace Re.Module.Zzz.Tests;

public sealed class ZzzGameTests
{
    [Fact]
    public void DescriptorCarriesTheVerifiedGlobalZzzFacts()
    {
        var game = ZzzGame.Descriptor;

        game.EcosystemId.Should().Be("eco:zzz");
        game.ModuleId.Should().Be("zzz");
        game.DisplayName.Should().Be("Zenless Zone Zero");
        game.BranchBiz.Should().Be("nap_global");
        game.BranchGameId.Should().Be("U5hbdsT9W7");
        game.LauncherId.Should().Be("VYTpXlbWo8");
        game.Region.Should().Be("global");
        game.ExecutableName.Should().Be("ZenlessZoneZero.exe");
        game.DataDirectoryName.Should().Be("ZenlessZoneZero_Data");
        game.ConfigFileName.Should().Be("config.ini");
        game.GameDirectoryVariable.Should().Be("RL_ZZZ_DIR");
        game.ScreenshotDirectoryName.Should().Be("ScreenShot");
        game.LogDirectorySegments.Should().Equal(
            "AppData", "LocalLow", "miHoYo", "ZenlessZoneZero");
        game.LogFileNames.Should().BeEmpty(
            "HYP publishes no fixed file name, so only files that exist are declared");
        game.InstanceId.Should().Be("install");
        game.UpdateCommand.Should().Be("rl zzz update open --allow-launch");
    }

    [Fact]
    public void DescriptorNeverInventsSteamOrAppInfo()
    {
        var game = ZzzGame.Descriptor;

        game.AppInfoFileName.Should().BeNull();
        game.SteamAppId.Should().BeNull();
        game.SteamRegistryKey.Should().BeNull();
        game.SteamRunUrl.Should().BeNull();
    }

    [Fact]
    public void ProbeLayoutRequiresTheClientDataFolderAndVersionDocument()
    {
        var layout = ZzzGame.Descriptor.ProbeLayout;

        layout.Executable.Should().Be("ZenlessZoneZero.exe");
        layout.MinimumExecutableBytes.Should().Be(64 * 1024 + 1);
        layout.Directories.Should().Contain("ZenlessZoneZero_Data");
        layout.Files.Should().Contain("config.ini");
    }

    [Fact]
    public void UserDataIsNotClaimedWhenTheCompanyFolderVaries()
    {
        var game = ZzzGame.Descriptor;

        game.UserDataSegments.Should().BeEmpty(
            "the LocalLow company folder differs between global and CN builds");
        game.UserDataRoot("/home/user/.local/share").Should().BeNull();
        game.DefaultRoots("/programs")
            .Should().Contain(Path.Combine("/programs", "HoYoPlay", "games", "ZenlessZoneZero Game"));
    }
}
