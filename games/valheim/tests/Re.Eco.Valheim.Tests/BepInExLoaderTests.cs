using System.Text.Json;
using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class BepInExLoaderTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task InstallsThePackStrippingTheWrapperAndRecordingEveryFile()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);

        var result = await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);

        result.State.Installed.Should().BeTrue();
        result.State.FileCount.Should().BeGreaterThan(5);
        File.Exists(Path.Combine(layout.GameDirectory!, "BepInEx", "core", "BepInEx.Preloader.dll"))
            .Should().BeTrue();
        File.Exists(Path.Combine(layout.GameDirectory!, "doorstop_config.ini"))
            .Should().BeTrue();
        Directory.Exists(Path.Combine(layout.GameDirectory!, "BepInExPack_Valheim"))
            .Should().BeFalse();
        File.Exists(Path.Combine(layout.GameDirectory!, "README.md")).Should().BeFalse();
        var script = Path.Combine(layout.GameDirectory!, ValheimSteam.StartScript);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(script).Should().HaveFlag(UnixFileMode.UserExecute);
        }
        var manifest = JsonSerializer.Deserialize<ValheimLoaderManifest>(
            File.ReadAllText(layout.LoaderFile),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        manifest.Version.Should().Be("5.4.2360");
        manifest.Files.Should().Contain(file => file.Path == "BepInEx/core/BepInEx.dll");
        manifest.Files.Should().OnlyContain(file => file.Sha256.Length == 64);
    }

    [Fact]
    public async Task SecondInstallOfTheSameVersionIsIdempotent()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);

        var second = await loader.InstallAsync(
            TestZips.LoaderPack(), "5.4.2360", false, default);

        second.AlreadyInstalled.Should().BeTrue();
        second.Written.Should().Be(0);
    }

    [Fact]
    public async Task UnknownFilesAtTheTargetNeedForce()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);
        Directory.CreateDirectory(Path.Combine(layout.GameDirectory!, "BepInEx"));
        File.WriteAllText(
            Path.Combine(layout.GameDirectory!, "BepInEx", "unknown.dll"), "user file");

        var act = () => loader.InstallAsync(
            TestZips.LoaderPack(), "5.4.2360", false, default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--force*");

        var forced = await loader.InstallAsync(
            TestZips.LoaderPack(), "5.4.2360", true, default);
        forced.State.Installed.Should().BeTrue();
        File.Exists(Path.Combine(layout.GameDirectory!, "BepInEx", "unknown.dll"))
            .Should().BeTrue();
    }

    [Fact]
    public async Task RemovalKeepsFilesChangedAfterInstall()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        var changed = Path.Combine(layout.GameDirectory!, "BepInEx", "config", "BepInEx.cfg");
        await File.WriteAllTextAsync(changed, "user configuration");

        var result = await loader.RemoveAsync(default);

        result.Kept.Should().Contain("BepInEx/config/BepInEx.cfg");
        File.Exists(changed).Should().BeTrue();
        File.Exists(Path.Combine(layout.GameDirectory!, "BepInEx", "core", "BepInEx.dll"))
            .Should().BeFalse();
        File.Exists(layout.LoaderFile).Should().BeFalse();
        loader.Inspect().Installed.Should().BeFalse();
    }

    [Fact]
    public async Task RemovalNeverDeletesLoaderFilesReachedThroughAProfileLink()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        var gameConfig = Path.Combine(layout.GameDirectory!, "BepInEx", "config");
        var profileConfig = Path.Combine(_tree.PathOf("profile"), "BepInEx", "config");
        Directory.CreateDirectory(profileConfig);
        File.Move(
            Path.Combine(gameConfig, "BepInEx.cfg"),
            Path.Combine(profileConfig, "BepInEx.cfg"));
        Directory.Delete(gameConfig, recursive: true);
        Directory.CreateSymbolicLink(gameConfig, profileConfig);

        var result = await loader.RemoveAsync(default);

        result.Kept.Should().Contain(path => path.Contains("BepInEx/config/BepInEx.cfg"));
        File.Exists(Path.Combine(profileConfig, "BepInEx.cfg")).Should().BeTrue();
        File.Exists(Path.Combine(layout.GameDirectory!, "BepInEx", "core", "BepInEx.dll"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task InstallAndRemovalRefuseWhileTheGameRuns()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout, isGameRunning: () => true);

        var install = () => loader.InstallAsync(
            TestZips.LoaderPack(), "5.4.2360", false, default);
        var remove = () => loader.RemoveAsync(default);

        await install.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*running*");
        await remove.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*running*");
    }

    [Theory]
    [InlineData("../evil.dll")]
    [InlineData("/absolute.dll")]
    [InlineData("BepInEx/../../evil.dll")]
    [InlineData("C:/evil.dll")]
    public void SafeZipRejectsTraversalPaths(string path)
    {
        var zip = TestZips.Create((path, "evil"));

        var act = () => SafeZip.Read(zip);

        act.Should().Throw<InvalidDataException>();
    }

    [Fact]
    public void SafeZipRejectsSymbolicLinks()
    {
        var zip = TestZips.Symlink("BepInEx/core/evil.dll", "/etc/passwd");

        var act = () => SafeZip.Read(zip);

        act.Should().Throw<InvalidDataException>().WithMessage("*symbolic link*");
    }

    [Fact]
    public async Task UnsafeArchiveLeavesNoFileOutsideTheGameDirectory()
    {
        var layout = GameLayout();
        var loader = new BepInExLoader(layout);
        var zip = TestZips.Create(
            ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "preloader"),
            ("BepInExPack_Valheim/../escaped.dll", "evil"));

        var act = () => loader.InstallAsync(zip, "1.0.0", false, default);

        await act.Should().ThrowAsync<InvalidDataException>();
        File.Exists(Path.Combine(layout.GameDirectory!, "escaped.dll")).Should().BeFalse();
        File.Exists(Path.Combine(_tree.Root, "escaped.dll")).Should().BeFalse();
    }

    private ValheimLayout GameLayout()
    {
        var game = _tree.PathOf("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "game");
        return ValheimLayout.Create(_tree.PathOf("data"), game);
    }
}
