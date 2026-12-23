using FluentAssertions;
using Re.Eco.HoYo;

namespace Re.Module.HoYo.Tests;

/// <summary>Shared descriptor tests for HoYo games without Steam support.</summary>
public abstract class HoYoGameTests
{
    protected abstract HoYoModuleTestProfile Profile { get; }

    [Fact]
    public void DescriptorNeverInventsSteamOrAppInfo()
    {
        var game = Profile.Descriptor;

        game.AppInfoFileName.Should().BeNull();
        game.SteamAppId.Should().BeNull();
        game.SteamRegistryKey.Should().BeNull();
        game.SteamRunUrl.Should().BeNull();
    }

    [Fact]
    public void ProbeLayoutRequiresTheClientDataFolderAndVersionDocument()
    {
        var layout = Profile.Descriptor.ProbeLayout;

        layout.Executable.Should().Be(Profile.ExecutableName);
        layout.MinimumExecutableBytes.Should().Be(64 * 1024 + 1);
        layout.Directories.Should().Contain(Profile.DataDirectoryName);
        layout.Files.Should().Contain(Profile.ConfigFileName);
    }

    protected void AssertDescriptorFacts()
    {
        var game = Profile.Descriptor;

        game.EcosystemId.Should().Be(Profile.EcosystemId);
        game.ModuleId.Should().Be(Profile.ModuleId);
        game.DisplayName.Should().Be(Profile.DisplayName);
        game.BranchBiz.Should().Be(Profile.BranchBiz);
        game.BranchGameId.Should().Be(Profile.BranchGameId);
        game.LauncherId.Should().Be(Profile.LauncherId);
        game.Region.Should().Be(Profile.Region);
        game.ExecutableName.Should().Be(Profile.ExecutableName);
        game.DataDirectoryName.Should().Be(Profile.DataDirectoryName);
        game.ConfigFileName.Should().Be(Profile.ConfigFileName);
        game.GameDirectoryVariable.Should().Be(Profile.GameDirectoryVariable);
        game.ScreenshotDirectoryName.Should().Be(Profile.ScreenshotDirectoryName);
        game.LogDirectorySegments.Should().Equal(Profile.LogDirectorySegments);
        if (Profile.LogFileNames.Length == 0)
            game.LogFileNames.Should().BeEmpty(Profile.LogFileNamesReason);
        else
            game.LogFileNames.Should().Equal(Profile.LogFileNames);
        if (Profile.CrashFilePrefix is not null)
            game.CrashFilePrefix.Should().Be(Profile.CrashFilePrefix);
        game.InstanceId.Should().Be("install");
        game.UpdateCommand.Should().Be($"rl {Profile.ModuleId} update open --allow-launch");
    }

    protected void AssertUserDataAndDefaultRoots()
    {
        var game = Profile.Descriptor;

        if (Profile.UserDataSegments is not { Length: > 0 })
        {
            game.UserDataSegments.Should().BeEmpty(Profile.UserDataReason);
            game.UserDataRoot("/home/user/.local/share").Should().BeNull();
        }
        else
        {
            game.UserDataRoot("/home/user/.local/share").Should().Be(
                Path.Combine(["/home/user/.local/share", .. Profile.UserDataSegments]));
        }
        game.DefaultRoots("/programs").Should().Contain(
            Path.Combine(["/programs", .. Profile.DefaultInstallPath]));
    }
}
