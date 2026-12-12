using FluentAssertions;
using Re.Steam;

namespace Re.Eco.RimWorld.Tests;

/// <summary>Workspace behavior ties discovery, ModsConfig, sorting, profiles and launch together
/// without a real game process or the user's directories.</summary>
public sealed class RimWorldWorkspaceTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void StatusAndListingReadTheActiveSetFromModsConfig()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha", name: "Alpha");
        _tree.CreateMod(game, "Beta", "author.beta", name: "Beta");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.alpha"]);
        var workspace = Workspace(game, config);

        var status = workspace.Status();

        status.Found.Should().BeTrue();
        status.ModCount.Should().Be(3);
        status.ActiveCount.Should().Be(1);
        status.ModsConfigPresent.Should().BeTrue();
        status.GameRunning.Should().BeFalse();
        workspace.ListMods(includeInactive: false).Mods.Should().ContainSingle()
            .Which.PackageId.Should().Be("author.alpha");
        workspace.ListMods(includeInactive: true).Total.Should().Be(3);
        workspace.ListMods(includeInactive: true, "beta").Mods.Should().ContainSingle()
            .Which.PackageId.Should().Be("author.beta");
    }

    [Fact]
    public void ApplySortWritesTheComputedOrderAndBacksUpTheOldFile()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "A", "a.base");
        _tree.CreateMod(game, "B", "b.dependent", dependencies: ["a.base"]);
        var config = _tree.Combine("config");
        var path = _tree.WriteModsConfig(config, ["b.dependent", "a.base"]);
        var original = File.ReadAllText(path);
        var workspace = Workspace(game, config);

        var outcome = workspace.ApplySort(force: false);

        outcome.Applied.Should().BeTrue();
        outcome.Sort.Order.Should().Equal("a.base", "b.dependent");
        var snapshot = new RimWorldModsConfigFile(
            path, _tree.Combine("backups"), () => false).Read();
        snapshot.ActiveMods.Should().Equal("a.base", "b.dependent");
        var backups = Path.Combine(_tree.Combine("data"), "rimworld", "backups");
        Directory.GetFiles(backups).Should().ContainSingle();
        original.Should().Contain("b.dependent");
    }

    [Fact]
    public void UninstalledActiveModsBlockASortAndPointStatusAtValidation()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.alpha", "ghost.mod"]);
        var workspace = Workspace(game, config);

        var status = workspace.Status();
        var preview = workspace.SortPreview();
        var apply = () => workspace.ApplySort(force: false);

        status.LoadOrderClean.Should().BeFalse();
        status.Next.Should().Contain("mods validate");
        preview.Sort.MissingActiveMods.Should().ContainSingle().Which.Should().Be("ghost.mod");
        apply.Should().Throw<InvalidOperationException>().WithMessage("*uninstalled active mods*");
    }

    [Fact]
    public void ApplySortRefusesWhileTheGameRuns()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: config,
            isGameRunning: () => true,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));

        var apply = () => workspace.ApplySort(force: true);

        apply.Should().Throw<InvalidOperationException>().WithMessage("*running*");
    }

    [Fact]
    public void ApplySortRefusesACycleUnlessForced()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "A", "a.one", loadBefore: ["b.two"]);
        _tree.CreateMod(game, "B", "b.two", loadBefore: ["a.one"]);
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["a.one", "b.two"]);
        var workspace = Workspace(game, config);

        var apply = () => workspace.ApplySort(force: false);

        apply.Should().Throw<InvalidOperationException>().WithMessage("*--force*");
        var forced = workspace.ApplySort(force: true);
        forced.Applied.Should().BeTrue();
        forced.Sort.CycleMembers.Should().BeEquivalentTo("a.one", "b.two");
    }

    [Fact]
    public void EnableAndDisableWriteCanonicalPackageIdsImmediately()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Mixed", "Author.Mixed");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, []);
        var workspace = Workspace(game, config);

        workspace.SetActive(["author.mixed"], enabled: true);
        workspace.ListMods(includeInactive: false).Mods.Should().ContainSingle()
            .Which.PackageId.Should().Be("Author.Mixed");

        workspace.SetActive(["AUTHOR.MIXED"], enabled: false);
        workspace.ListMods(includeInactive: false).Mods.Should().BeEmpty();
    }

    [Fact]
    public void SetupPersistsAndClearsTheExplicitGameDirectory()
    {
        var game = _tree.CreateGame();
        var workspace = Workspace(null, null);

        var saved = workspace.Setup(game, null, clear: false);
        saved.GameDir.Should().Be(Path.GetFullPath(game));
        workspace.ResolveInstall().GameDir.Should().Be(Path.GetFullPath(game));
        workspace.ResolveInstall().Source.Should().Be("settings");

        var cleared = workspace.Setup(null, null, clear: true);
        cleared.Cleared.Should().BeTrue();
        workspace.ResolveInstall().Found.Should().BeFalse();
    }

    [Fact]
    public void SetupRejectsAPathThatIsNotARimWorldInstall()
    {
        var workspace = Workspace(null, null);
        var notGame = _tree.Combine("empty");
        Directory.CreateDirectory(notGame);

        var setup = () => workspace.Setup(notGame, null, clear: false);

        setup.Should().Throw<InvalidOperationException>().WithMessage("*does not look like*");
    }

    [Fact]
    public void ProfilesCaptureAndApplyTheActiveSet()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.alpha"]);
        var workspace = Workspace(game, config);

        var saved = workspace.SaveProfile("alpha-only", overwrite: false);
        saved.Profile.ActiveMods.Should().Equal("author.alpha");
        workspace.ListProfiles().Profiles.Should().ContainSingle()
            .Which.Name.Should().Be("alpha-only");

        var applied = workspace.ApplyProfile("alpha-only");
        applied.Action.Should().Be("apply");
        applied.MissingMods.Should().BeEmpty();
        applied.Path.Should().Be(Path.Combine(config, "Config", "ModsConfig.xml"));
    }

    [Fact]
    public void ImportRequiresConsentAndRefusesWhileRunning()
    {
        var game = _tree.CreateGame();
        var zip = _tree.Combine("mod.zip");
        TestTree.CreateZip(zip, [
            ("About/About.xml", TestTree.AboutXml("author.imported", "Imported")),
        ]);
        var workspace = Workspace(game, _tree.Combine("config"));

        var withoutConsent = () => workspace.ImportMod(zip, null, confirmed: false);

        withoutConsent.Should().Throw<InvalidOperationException>().WithMessage("*--yes*");
        var running = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: _tree.Combine("config"),
            isGameRunning: () => true,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));
        var whileRunning = () => running.ImportMod(zip, null, confirmed: true);
        whileRunning.Should().Throw<InvalidOperationException>().WithMessage("*running*");

        var imported = workspace.ImportMod(zip, null, confirmed: true);
        imported.PackageId.Should().Be("author.imported");
    }

    [Fact]
    public void EnablingOnAMissingConfigKeepsOfficialContentActive()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        var workspace = Workspace(game, config);

        workspace.SetActive(["author.alpha"], enabled: true);

        File.Exists(Path.Combine(config, "Config", "ModsConfig.xml")).Should().BeTrue();
        var snapshot = new RimWorldModsConfigFile(
            Path.Combine(config, "Config", "ModsConfig.xml"),
            _tree.Combine("backups"),
            () => false).Read();
        snapshot.ActiveMods.Should().Contain("ludeon.rimworld");
        snapshot.ActiveMods.Should().Contain("author.alpha");
    }

    [Fact]
    public void VersionParsingUsesTheMajorMinorPair()
    {
        var version = RimWorldVersion.Parse("1.6.4633 rev1270");

        version.Should().NotBeNull();
        version!.Raw.Should().Be("1.6.4633 rev1270");
        version.MajorMinor.Should().Be("1.6");
        RimWorldVersion.Parse("not a version").Should().BeNull();
        RimWorldVersion.Parse(null).Should().BeNull();
    }

    [Fact]
    public async Task SteamLaunchTreatsAHandoffAsStartedAndUsesTheInjectedClient()
    {
        _tree.CreateGame("steam/steamapps/common/RimWorld");
        _tree.Write("steam/steamapps/appmanifest_294100.acf", """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "123"
            }
            """);
        var steam = SteamEnvironment.Discover(
            [RimWorldDiscovery.SteamAppId],
            new SteamDiscoveryOptions(Root: _tree.Combine("steam"), Home: _tree.Root))!;
        var runner = new RecordingSteamRunner();
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            steam: steam,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"),
            xdgConfigHome: _tree.Combine("config"),
            steamClient: new SteamClient(steam, runner));

        var result = await workspace.LaunchViaSteamAsync(true, [], default);

        result.Preview.Should().BeFalse();
        result.Launched.Should().BeTrue();
        result.Error.Should().BeNull();
        runner.Requests.Should().ContainSingle();
        runner.Requests[0].Arguments.Should().Contain("steam://run/294100");
    }

    private RimWorldWorkspace Workspace(string? game, string? config)
    {
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: config,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));
        workspace.Bind(new TestJournal());
        return workspace;
    }

    private sealed class RecordingSteamRunner : ISteamCommandRunner
    {
        public List<SteamCommandSpec> Requests { get; } = [];

        public Task<SteamCommandResult> RunAsync(SteamCommandSpec spec, CancellationToken ct)
        {
            Requests.Add(spec);
            return Task.FromResult(new SteamCommandResult(true, null, string.Empty, string.Empty));
        }
    }
}
