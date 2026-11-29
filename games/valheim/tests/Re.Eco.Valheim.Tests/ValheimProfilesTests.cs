using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimProfilesTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task CreateMakesTheContentDirectoriesAndCopiesTheLoaderConfig()
    {
        var (layout, loader, profiles) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);

        var profile = profiles.Create("testing");

        profile.Name.Should().Be("testing");
        Directory.Exists(Path.Combine(profile.Path, "BepInEx", "plugins")).Should().BeTrue();
        File.Exists(Path.Combine(profile.Path, "BepInEx", "config", "BepInEx.cfg"))
            .Should().BeTrue();
        File.Exists(layout.ProfileFile("testing")).Should().BeTrue();
    }

    [Fact]
    public void FirstRunCreatesAndActivatesTheDefaultProfile()
    {
        var (_, _, profiles) = Setup();

        var active = profiles.EnsureDefaultActive();

        active.Should().Be(ValheimProfileNames.DefaultName);
        profiles.List().Should().ContainSingle()
            .Which.Active.Should().BeTrue();
        profiles.ActiveName.Should().Be(ValheimProfileNames.DefaultName);
    }

    [Fact]
    public async Task ActivationLinksTheFourContentDirectoriesAtTheProfile()
    {
        var (layout, loader, profiles) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        profiles.Create("one");
        profiles.Create("two");

        var result = profiles.Activate("one", adopt: false);

        result.Profile.Active.Should().BeTrue();
        foreach (var content in new[] { "plugins", "config", "patchers", "monomod" })
        {
            var target = Path.Combine(layout.GameDirectory!, "BepInEx", content);
            new DirectoryInfo(target).LinkTarget.Should().NotBeNull();
            Path.GetFullPath(new DirectoryInfo(target).LinkTarget!)
                .Should().Be(Path.GetFullPath(
                    Path.Combine(layout.ProfileRoot("one"), "BepInEx", content)));
        }

        profiles.Activate("two", adopt: false);

        foreach (var content in new[] { "plugins", "config", "patchers", "monomod" })
        {
            var target = Path.Combine(layout.GameDirectory!, "BepInEx", content);
            Path.GetFullPath(new DirectoryInfo(target).LinkTarget!)
                .Should().Be(Path.GetFullPath(
                    Path.Combine(layout.ProfileRoot("two"), "BepInEx", content)));
        }
        profiles.ActiveName.Should().Be("two");
    }

    [Fact]
    public async Task FreshGameLoaderConfigIsAdoptedWithoutTheAdoptFlag()
    {
        var (layout, loader, profiles) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        profiles.Create("default");
        var profileConfig = Path.Combine(
            layout.ProfileRoot("default"), "BepInEx", "config", "BepInEx.cfg");
        File.Delete(profileConfig);

        profiles.Activate("default", adopt: false);

        File.Exists(profileConfig).Should().BeTrue();
        File.Exists(Path.Combine(layout.GameDirectory!, "BepInEx", "config", "BepInEx.cfg"))
            .Should().BeTrue("the game path is now a link to the profile");
    }

    [Fact]
    public void FreshGameEmptyLoaderDirectoriesAreReplacedByLinks()
    {
        var game = _tree.PathOf("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "game");
        var layout = ValheimLayout.Create(_tree.PathOf("data"), game);
        var loader = new BepInExLoader(layout);
        Directory.CreateDirectory(Path.Combine(game, "BepInEx", "plugins"));
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        profiles.Create("default");

        var result = profiles.Activate("default", adopt: false);

        result.Profile.Active.Should().BeTrue();
        new DirectoryInfo(Path.Combine(game, "BepInEx", "plugins")).LinkTarget
            .Should().NotBeNull();
    }

    [Fact]
    public async Task RealNonEmptyDirectoryNeedsAdoptAndIsMoved()
    {
        var (layout, loader, profiles) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        profiles.Create("default");
        var plugins = Path.Combine(layout.GameDirectory!, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(plugins, "user.dll"), "user content");

        var refuse = () => profiles.Activate("default", adopt: false);

        refuse.Should().Throw<InvalidOperationException>().WithMessage("*--adopt*");

        var result = profiles.Activate("default", adopt: true);

        result.Adopted.Should().Contain("plugins/user.dll");
        File.Exists(Path.Combine(
                layout.ProfileRoot("default"), "BepInEx", "plugins", "user.dll"))
            .Should().BeTrue();
        new DirectoryInfo(plugins).LinkTarget.Should().NotBeNull();
    }

    [Fact]
    public async Task ActivationRefusesWhileTheGameRuns()
    {
        var (layout, loader, _) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout), isGameRunning: () => true);
        profiles.Create("default");

        var act = () => profiles.Activate("default", adopt: false);

        act.Should().Throw<InvalidOperationException>().WithMessage("*running*");
    }

    [Fact]
    public async Task DeletingProfilesNeverTouchesTheGameDirectory()
    {
        var (layout, loader, profiles) = Setup();
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        profiles.Create("one");
        profiles.Create("two");
        profiles.Activate("two", adopt: false);
        var gameMarker = Path.Combine(layout.GameDirectory!, "BepInEx", "core", "BepInEx.dll");

        profiles.Delete("one");
        Directory.Exists(layout.ProfileRoot("one")).Should().BeFalse();
        File.Exists(gameMarker).Should().BeTrue();

        var active = () => profiles.Delete("two");
        active.Should().Throw<InvalidOperationException>().WithMessage("*active*");
    }

    [Fact]
    public void ProfileNamesRejectTraversal()
    {
        var (_, _, profiles) = Setup();

        var act = () => profiles.Create("../escape");

        act.Should().Throw<ArgumentException>();
    }

    private (ValheimLayout Layout, BepInExLoader Loader, ValheimProfiles Profiles) Setup(
        Func<bool>? running = null)
    {
        var game = _tree.PathOf("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "game");
        var layout = ValheimLayout.Create(_tree.PathOf("data"), game);
        var loader = new BepInExLoader(layout, running);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout), isGameRunning: running);
        return (layout, loader, profiles);
    }
}
