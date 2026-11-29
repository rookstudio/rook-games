using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimModsTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task MapsRootDllsPluginsLegacyPatchersMonomodAndConfig()
    {
        var (layout, _, _, mods, client) = Setup();
        client.Add("Author", "Thing", "1.0.0", TestZips.Create(
            ("Thing.dll", "root"),
            ("plugins/Inner.dll", "inner"),
            ("BepInEx/plugins/Legacy.dll", "legacy"),
            ("patchers/Patcher.dll", "patcher"),
            ("monomod/Mono.dll", "mono"),
            ("config/thing.cfg", "config"),
            ("README.md", "docs"),
            ("manifest.json", "{}"),
            ("icon.png", "png")));

        var result = await mods.InstallAsync(["Author/Thing"], default);

        result.Loader.Should().NotBeNull();
        var profile = layout.ProfileRoot(ValheimProfileNames.DefaultName);
        File.Exists(Path.Combine(profile, "BepInEx/plugins/Author-Thing/Thing.dll"))
            .Should().BeTrue();
        File.Exists(Path.Combine(profile, "BepInEx/plugins/Author-Thing/Inner.dll"))
            .Should().BeTrue();
        File.Exists(Path.Combine(profile, "BepInEx/plugins/Author-Thing/Legacy.dll"))
            .Should().BeTrue();
        File.Exists(Path.Combine(profile, "BepInEx/patchers/Patcher.dll")).Should().BeTrue();
        File.Exists(Path.Combine(profile, "BepInEx/monomod/Mono.dll")).Should().BeTrue();
        File.Exists(Path.Combine(profile, "BepInEx/config/thing.cfg")).Should().BeTrue();
        File.Exists(Path.Combine(profile, "README.md")).Should().BeFalse();
        var installed = mods.List(all: true).Should().ContainSingle().Subject;
        installed.Key.Should().Be("Author/Thing");
        installed.Files.Should().HaveCount(6);
    }

    [Fact]
    public async Task AnInstalledNewerLoaderIsNeverDowngradedByAPinnedDependency()
    {
        var (_, loader, _, mods, client) = Setup();
        client.Add(
            ValheimSteam.LoaderNamespace,
            ValheimSteam.LoaderName,
            "5.4.2360",
            TestZips.LoaderPack());
        await loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default);
        client.Add("Jotunn", "Jotunn", "2.30.3", TestZips.Create(
            ("plugins/Jotunn.dll", "jotunn")),
            "denikson-BepInExPack_Valheim-5.4.2333");
        client.AddSearch("Jotunn", new ThunderstorePackageSummary(
            "Jotunn", "Jotunn", "Jotunn library", 10, null, false, null));

        var result = await mods.InstallAsync(["Jotunn"], default);

        result.Loader.Should().BeNull();
        result.Warnings.Should().Contain(warning => warning.Contains("pinned"));
        loader.Inspect().Version.Should().Be("5.4.2360");
        mods.List(all: true).Should().ContainSingle()
            .Which.Key.Should().Be("Jotunn/Jotunn");
        mods.List(all: true).Should().NotContain(package =>
            package.Key.Contains("BepInExPack", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingLoaderIsInstalledAtTheLatestVersion()
    {
        var (_, loader, _, mods, client) = Setup();
        client.Add(
            ValheimSteam.LoaderNamespace,
            ValheimSteam.LoaderName,
            "5.4.2360",
            TestZips.LoaderPack());
        client.Add("Jotunn", "Jotunn", "2.30.3", TestZips.Create(
            ("plugins/Jotunn.dll", "jotunn")),
            "denikson-BepInExPack_Valheim-5.4.2333");
        client.AddSearch("Jotunn", new ThunderstorePackageSummary(
            "Jotunn", "Jotunn", "Jotunn library", 10, null, false, null));

        var result = await mods.InstallAsync(["Jotunn"], default);

        result.Loader.Should().NotBeNull();
        result.Loader!.State.Version.Should().Be("5.4.2360");
        result.LoaderWasPresent.Should().BeFalse();
        loader.Inspect().Installed.Should().BeTrue();
        mods.List(all: true).Should().ContainSingle()
            .Which.Key.Should().Be("Jotunn/Jotunn");
    }

    [Fact]
    public async Task ResolvesExactDependenciesRecursively()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("Author", "A", "1.0.0", TestZips.Create(("plugins/A.dll", "a")),
            "Dep-B-1.0.0", "Dep-C-1.0.0");
        client.Add("Dep", "B", "1.0.0", TestZips.Create(("plugins/B.dll", "b")),
            "Dep-D-1.0.0");
        client.Add("Dep", "C", "1.0.0", TestZips.Create(("plugins/C.dll", "c")));
        client.Add("Dep", "D", "1.0.0", TestZips.Create(("plugins/D.dll", "d")));

        var result = await mods.InstallAsync(["Author/A"], default);

        result.Requested.Should().ContainSingle().Which.Key.Should().Be("Author/A");
        result.Dependencies.Select(package => package.Key).Should()
            .BeEquivalentTo(["Dep/B", "Dep/C", "Dep/D"]);
        mods.List(all: true).Select(package => package.Key).Should()
            .BeEquivalentTo(["Author/A", "Dep/B", "Dep/C", "Dep/D"]);
    }

    [Fact]
    public async Task TwoPackagesWritingTheSameFileAreRefusedByName()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("P1", "One", "1.0.0", TestZips.Create(("patchers/shared.dll", "one")));
        client.Add("P2", "Two", "1.0.0", TestZips.Create(("patchers/shared.dll", "two")));

        var act = () => mods.InstallAsync(["P1/One", "P2/Two"], default);

        var exception = await act.Should().ThrowAsync<InvalidOperationException>();
        exception.Which.Message.Should().Contain("P1/One").And.Contain("P2/Two");
        mods.List(all: true).Should().BeEmpty();
    }

    [Fact]
    public async Task DisablingADependencyRefusesEnabledDependentsUnlessForced()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("Author", "A", "1.0.0", TestZips.Create(("plugins/A.dll", "a")),
            "Author-B-1.0.0");
        client.Add("Author", "B", "1.0.0", TestZips.Create(("plugins/B.dll", "b")));
        await mods.InstallAsync(["Author/A"], default);

        var refuse = () => mods.SetEnabled(["Author/B"], enabled: false, force: false);
        refuse.Should().Throw<InvalidOperationException>().WithMessage("*Author/A*");

        var forced = mods.SetEnabled(["Author/B"], enabled: false, force: true);

        forced.DisabledDependents.Should().Contain("Author/A");
        mods.List(all: true).Should().OnlyContain(package => !package.Enabled);
    }

    [Fact]
    public async Task RemovingKeepsFilesChangedAfterInstall()
    {
        var (layout, _, _, mods, client) = Setup();
        client.Add("Author", "A", "1.0.0", TestZips.Create(
            ("plugins/One.dll", "one"),
            ("plugins/Two.dll", "two")));
        await mods.InstallAsync(["Author/A"], default);
        var changed = Path.Combine(
            layout.ProfileRoot(ValheimProfileNames.DefaultName),
            "BepInEx/plugins/Author-A/One.dll");
        await File.WriteAllTextAsync(changed, "user changed");

        var result = mods.Remove(["Author/A"], force: false);

        result.Removed.Should().Contain("Author/A");
        result.Kept.Should().Contain("BepInEx/plugins/Author-A/One.dll");
        File.Exists(changed).Should().BeTrue();
        File.Exists(Path.Combine(
                layout.ProfileRoot(ValheimProfileNames.DefaultName),
                "BepInEx/plugins/Author-A/Two.dll"))
            .Should().BeFalse();
        mods.List(all: true).Should().BeEmpty();
    }

    [Fact]
    public async Task RemovingAnEnabledDependencyRefusesUnlessForced()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("Author", "A", "1.0.0", TestZips.Create(("plugins/A.dll", "a")),
            "Author-B-1.0.0");
        client.Add("Author", "B", "1.0.0", TestZips.Create(("plugins/B.dll", "b")));
        await mods.InstallAsync(["Author/A"], default);

        var refuse = () => mods.Remove(["Author/B"], force: false);
        refuse.Should().Throw<InvalidOperationException>().WithMessage("*Author/A*");

        var forced = mods.Remove(["Author/B"], force: true);
        forced.Removed.Should().Contain("Author/B");
        forced.DisabledDependents.Should().Contain("Author/A");
        mods.List(all: true).Should().ContainSingle()
            .Which.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task OutdatedAndUpdateUseTheLatestVersion()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("Author", "A", "1.0.0", TestZips.Create(("plugins/A.dll", "old")));
        client.Add("Author", "A", "1.1.0", TestZips.Create(("plugins/A.dll", "new")));
        await mods.InstallAsync(["Author/A@1.0.0"], default);

        var outdated = await mods.OutdatedAsync([], default);
        outdated.Packages.Should().ContainSingle()
            .Which.LatestVersion.Should().Be("1.1.0");

        var update = await mods.UpdateAsync(["all"], default);

        update.Updated.Should().ContainSingle()
            .Which.LatestVersion.Should().Be("1.1.0");
        mods.List(all: true).Should().ContainSingle()
            .Which.Version.Should().Be("1.1.0");
    }

    [Fact]
    public async Task DisplayNameSearchResolvesAUniqueMatch()
    {
        var (_, _, _, mods, client) = Setup();
        client.Add("Jotunn", "Jotunn", "2.30.3", TestZips.Create(("plugins/Jotunn.dll", "j")));
        client.AddSearch("Jotunn", new ThunderstorePackageSummary(
            "Jotunn", "Jotunn", "Jotunn library", 10, null, false, null));

        var result = await mods.InstallAsync(["Jotunn"], default);

        result.Requested.Should().Contain(package => package.Key == "Jotunn/Jotunn");
    }

    [Fact]
    public async Task AmbiguousDisplayNameReturnsTheCandidateNames()
    {
        var (_, _, _, mods, client) = Setup();
        client.AddSearch("Many",
            new ThunderstorePackageSummary("One", "Many", null, 0, null, false, null),
            new ThunderstorePackageSummary("Two", "Many", null, 0, null, false, null));

        var act = () => mods.InstallAsync(["Many"], default);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*One-Many*Two-Many*");
    }

    [Fact]
    public async Task InstallRefusesWhileTheGameRuns()
    {
        var (_, _, _, mods, client) = Setup(running: () => true);
        client.Add("Author", "A", "1.0.0", TestZips.Create(("plugins/A.dll", "a")));

        var act = () => mods.InstallAsync(["Author/A"], default);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*running*");
    }

    private (ValheimLayout Layout, BepInExLoader Loader, ValheimProfiles Profiles,
        ValheimMods Mods, FakeThunderstore Client) Setup(Func<bool>? running = null)
    {
        var game = _tree.PathOf("game");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, ValheimSteam.LinuxExecutable), "game");
        var layout = ValheimLayout.Create(_tree.PathOf("data"), game);
        var loader = new BepInExLoader(layout, running);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout), isGameRunning: running);
        profiles.EnsureDefaultActive();
        var client = new FakeThunderstore();
        client.Add(
            ValheimSteam.LoaderNamespace,
            ValheimSteam.LoaderName,
            "5.4.2360",
            TestZips.LoaderPack());
        var mods = new ValheimMods(layout, client, loader, profiles, running);
        return (layout, loader, profiles, mods, client);
    }
}
