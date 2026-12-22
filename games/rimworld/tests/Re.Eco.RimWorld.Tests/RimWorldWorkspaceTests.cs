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
    public async Task ImportRequiresConsentAndRefusesWhileRunning()
    {
        var game = _tree.CreateGame();
        var zip = _tree.Combine("mod.zip");
        TestTree.CreateZip(zip, [
            ("About/About.xml", TestTree.AboutXml("author.imported", "Imported")),
        ]);
        var workspace = Workspace(game, _tree.Combine("config"));

        var withoutConsent = () => workspace.ImportModAsync(zip, null, confirmed: false);

        await FluentActions.Awaiting(withoutConsent)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*--yes*");
        var running = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: _tree.Combine("config"),
            isGameRunning: () => true,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));
        var whileRunning = () => running.ImportModAsync(zip, null, confirmed: true);
        await FluentActions.Awaiting(whileRunning)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*running*");

        var imported = await workspace.ImportModAsync(zip, null, confirmed: true);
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
    public void EnablingAModAutoEnablesInstalledDependencies()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Dependent", "a.dependent", dependencies: ["b.base"]);
        _tree.CreateMod(game, "Base", "b.base");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, []);
        var workspace = Workspace(game, config);

        var view = workspace.SetActive(["a.dependent"], enabled: true);

        view.Mods.Single(mod => mod.PackageId == "a.dependent").Active.Should().BeTrue();
        view.Mods.Single(mod => mod.PackageId == "b.base").Active.Should().BeTrue();
        view.AutoEnabled.Should().Equal("b.base");
        view.Warnings.Should().Contain(warning =>
            warning.Code == RimWorldDiagnosticCodes.AutoEnabled);
    }

    [Fact]
    public void AnActiveAlternativePreventsEnablingTheInstalledPrimary()
    {
        var game = _tree.CreateGame();
        _tree.CreateRawMod(
            "Dependent",
            """
            <ModMetaData>
              <name>Dependent</name><author>Test Author</author>
              <packageId>a.dependent</packageId>
              <modDependencies>
                <li>
                  <packageId>dep.primary</packageId>
                  <alternativePackageIds><li>dep.alternative</li></alternativePackageIds>
                </li>
              </modDependencies>
            </ModMetaData>
            """);
        _tree.CreateMod(game, "Primary", "dep.primary");
        _tree.CreateMod(game, "Alternative", "dep.alternative");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["dep.alternative"]);
        var workspace = Workspace(game, config);

        var view = workspace.SetActive(["a.dependent"], enabled: true);
        var deps = workspace.Dependencies();

        view.AutoEnabled.Should().BeEmpty();
        ReadActiveIds(workspace).Should().Contain("dep.alternative");
        ReadActiveIds(workspace).Should().NotContain("dep.primary");
        deps.Missing.Should().BeEmpty();
        deps.Inactive.Should().BeEmpty();
        deps.Satisfied.Should().Contain(entry => entry.PackageId == "dep.alternative");
    }

    [Fact]
    public void AutoEnableWalksThroughAnAlreadyActiveDependency()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Top", "a.top", dependencies: ["b.middle"]);
        _tree.CreateMod(game, "Middle", "b.middle", dependencies: ["c.base"]);
        _tree.CreateMod(game, "Base", "c.base");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["b.middle"]);
        var workspace = Workspace(game, config);

        var view = workspace.SetActive(["a.top"], enabled: true);

        view.AutoEnabled.Should().Equal("c.base");
        ReadActiveIds(workspace).Should().BeEquivalentTo("a.top", "b.middle", "c.base");
    }

    [Fact]
    public void DependenciesReportMissingInstallablePackages()
    {
        var game = _tree.CreateGame();
        _tree.CreateRawMod(
            "Needy",
            """
            <ModMetaData>
              <name>Needy</name><author>Test Author</author>
              <packageId>author.needy</packageId>
              <modDependencies>
                <li>
                  <packageId>missing.dep</packageId>
                  <displayName>Missing Dependency</displayName>
                  <steamWorkshopUrl>steam://url/CommunityFilePage/2557224146</steamWorkshopUrl>
                  <alternativePackageIds><li>missing.alternative</li></alternativePackageIds>
                </li>
              </modDependencies>
            </ModMetaData>
            """);
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.needy"]);
        var workspace = Workspace(game, config);

        var view = workspace.Dependencies();

        var missing = view.Missing.Should().ContainSingle().Subject;
        missing.PackageId.Should().Be("missing.dep");
        missing.DisplayName.Should().Be("Missing Dependency");
        missing.WorkshopId.Should().Be(2557224146);
        missing.AlternativePackageIds.Should().Equal("missing.alternative");
        missing.RequiredBy.Should().Equal("author.needy");
        missing.InstallCommand.Should().Contain("2557224146");
        view.Downloadable.Should().ContainSingle();
        view.Next.Should().Contain("mods install 2557224146");
    }

    [Fact]
    public void CommunityRulesFromTheDataRootChangeTheComputedOrder()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "First", "a.first");
        _tree.CreateMod(game, "Second", "b.second");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["a.first", "b.second"]);
        Directory.CreateDirectory(_tree.Combine("data", "rimworld", "rules"));
        _tree.Write(
            "data/rimworld/rules/communityRules.json",
            """
            {
              "rules": {
                "a.first": { "loadBottom": { "value": true } }
              }
            }
            """);
        var workspace = Workspace(game, config);

        var preview = workspace.SortPreview();
        var status = workspace.Status();

        preview.Sort.Order.Should().Equal("b.second", "a.first");
        preview.Sort.RulesApplied.Should().Be(1);
        status.RulesApplied.Should().Be(1);
        status.LoadOrderClean.Should().BeFalse();
    }

    [Fact]
    public void ALoadFoldersEntryMissingTheGameVersionIsADiagnostic()
    {
        var game = _tree.CreateGame();
        var mod = _tree.CreateMod(game, "OldFolders", "author.oldfolders");
        _tree.Write(
            Path.Combine(
                Path.GetRelativePath(_tree.Root, Path.Combine(mod, "LoadFolders.xml")))
                .Replace('\\', '/'),
            "<loadFolders><v1.5><li>1.5</li></v1.5></loadFolders>");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.oldfolders"]);
        var workspace = Workspace(game, config);

        var status = workspace.Status();
        var validation = workspace.Validate();

        status.SortDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.NoLoadFolder
            && diagnostic.PackageId == "author.oldfolders");
        validation.LoadFolderIssues.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task ImportRulesValidatesAndWritesOnlyWithConsent()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        var source = _tree.Write(
            "communityRules.json",
            """{ "rules": { "a.mod": { "loadAfter": { "b.base": {} } } } }""");
        var workspace = Workspace(game, config);

        var withoutConsent = () => workspace.ImportRulesAsync(
            source, user: false, overwrite: false, confirmed: false);
        await FluentActions.Awaiting(withoutConsent)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*--yes*");

        var imported = await workspace.ImportRulesAsync(
            source, user: false, overwrite: false, confirmed: true);
        imported.Count.Should().Be(1);
        File.Exists(imported.Target).Should().BeTrue();
        workspace.Rules.Count.Should().Be(1);

        var again = () => workspace.ImportRulesAsync(
            source, user: false, overwrite: false, confirmed: true);
        await FluentActions.Awaiting(again)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*--overwrite*");

        var bad = _tree.Write("bad-rules.json", "{ not json");
        var invalid = () => workspace.ImportRulesAsync(
            bad, user: true, overwrite: false, confirmed: true);
        await FluentActions.Awaiting(invalid)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*not valid JSON*");
        File.Exists(Path.Combine(workspace.RulesDirectory, "userRules.json")).Should().BeFalse();

        var empty = _tree.Write("empty-rules.json", "   ");
        var emptyImport = () => workspace.ImportRulesAsync(
            empty, user: true, overwrite: false, confirmed: true);
        await FluentActions.Awaiting(emptyImport)
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*empty*");
    }

    [Fact]
    public void AnEmptyRulesFileIsSkippedWithAWarningInsteadOfBreakingStatus()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["author.alpha"]);
        Directory.CreateDirectory(_tree.Combine("data", "rimworld", "rules"));
        _tree.Write("data/rimworld/rules/communityRules.json", "");
        _tree.Write(
            "data/rimworld/rules/userRules.json",
            """{ "rules": { "author.alpha": { "loadBottom": { "value": true } } } }""");
        var workspace = Workspace(game, config);

        var status = workspace.Status();

        status.Found.Should().BeTrue();
        status.RulesApplied.Should().Be(1);
        status.SortDiagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == RimWorldDiagnosticCodes.UnreadableRules);
    }

    [Fact]
    public async Task SteamLaunchHandsOffTheDocumentedUriWithoutStartingTheClient()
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
        var handoff = new RecordingHandoff();
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            steam: steam,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"),
            xdgConfigHome: _tree.Combine("config"),
            externalHandoff: handoff);

        var result = await workspace.LaunchViaSteamAsync(true, [], default);

        result.Preview.Should().BeFalse();
        result.Launched.Should().BeTrue();
        result.Error.Should().BeNull();
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be("steam://run/294100");
        request.Scheme.Should().Be("steam");
        request.Name.Should().Be(RimWorldSteamHandoff.UriLaunchable);
        request.Arguments.Should().BeNull();
    }

    [Fact]
    public async Task SteamLaunchWithArgumentsUsesTheDeclaredStoreAppHandoff()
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
        if (string.IsNullOrWhiteSpace(steam.Executable))
            return;
        var handoff = new RecordingHandoff();
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            steam: steam,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"),
            xdgConfigHome: _tree.Combine("config"),
            externalHandoff: handoff);

        var result = await workspace.LaunchViaSteamAsync(true, ["-quicktest"], default);

        result.Launched.Should().BeTrue();
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be(steam.Executable);
        request.Name.Should().Be(RimWorldSteamHandoff.StoreAppLaunchable);
        request.Scheme.Should().BeNull();
        request.Arguments.Should().Equal("-applaunch", "294100", "-quicktest");
    }

    [Fact]
    public void StateAndCacheRootsFollowTheModuleConventions()
    {
        var data = _tree.Combine("data");
        var cache = _tree.Combine("cache", "rimworld");
        var workspace = new RimWorldWorkspace(data, cacheRoot: cache);

        workspace.DataRoot.Should().Be(Path.Combine(Path.GetFullPath(data), "rimworld"));
        workspace.CacheRoot.Should().Be(Path.GetFullPath(cache));
        workspace.Workshop.RecordPath.Should()
            .Be(Path.Combine(Path.GetFullPath(data), "rimworld", "workshop.json"));
    }

    [Fact]
    public void SetupRefusesAPathOutsideTheDeclaredGrantedRoot()
    {
        var grantedRoot = _tree.Combine("granted");
        var outside = _tree.CreateGame("outside/RimWorld");
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: grantedRoot,
            environmentConfigDir: _tree.Combine("granted-config"));

        var setup = () => workspace.Setup(outside, null, clear: false);

        setup.Should().Throw<InvalidOperationException>()
            .WithMessage("*RL_RIMWORLD_DIR*");
    }

    private static IReadOnlyList<string> ReadActiveIds(RimWorldWorkspace workspace)
    {
        var install = workspace.ResolveInstall();
        return new RimWorldModsConfigFile(
            install.ModsConfigPath,
            Path.Combine(workspace.DataRoot, "backups"),
            () => false).Read().ActiveMods;
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("con.txt")]
    [InlineData("COM1")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    public void WindowsDeviceNamesAndTrailingDotsAreNotSafeFileStems(string name)
    {
        RimWorldNames.IsSafeFileStem(name).Should().BeFalse();
        var require = () => RimWorldNames.RequireProfileName(name);
        require.Should().Throw<InvalidOperationException>().WithMessage("*safe profile name*");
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
    public void ProfileApplyRefusesAVersionMismatchBeforeWriting()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        var modsConfig = _tree.WriteModsConfig(config, ["ludeon.rimworld"]);
        var workspace = Workspace(game, config);
        workspace.Profiles.Save(
            new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                "future",
                "1.7",
                DateTimeOffset.UtcNow,
                ["ludeon.rimworld"]),
            overwrite: false);
        var before = File.ReadAllBytes(modsConfig);

        var apply = () => workspace.ApplyProfile("future");

        apply.Should().Throw<InvalidOperationException>()
            .WithMessage("*profile-version-mismatch*1.7*");
        File.ReadAllBytes(modsConfig).Should().Equal(before);
    }

    [Fact]
    public void ProfileApplyRefusesMissingDlcBeforeWriting()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        var modsConfig = _tree.WriteModsConfig(config, ["ludeon.rimworld"]);
        var workspace = Workspace(game, config);
        workspace.Profiles.Save(
            new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                "dlc",
                "1.6",
                DateTimeOffset.UtcNow,
                ["ludeon.rimworld", "ludeon.rimworld.royalty"]),
            overwrite: false);
        var before = File.ReadAllBytes(modsConfig);

        var apply = () => workspace.ApplyProfile("dlc");

        apply.Should().Throw<InvalidOperationException>()
            .WithMessage("*profile-missing-dlc*royalty*");
        File.ReadAllBytes(modsConfig).Should().Equal(before);
    }

    [Fact]
    public void ProfileApplyWarnsAboutAMissingLocalModButStillWrites()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["ludeon.rimworld", "author.alpha"]);
        var workspace = Workspace(game, config);
        workspace.Profiles.Save(
            new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                "missing-mod",
                "1.6",
                DateTimeOffset.UtcNow,
                ["ludeon.rimworld", "author.alpha", "author.missing"]),
            overwrite: false);

        var applied = workspace.ApplyProfile("missing-mod");

        applied.MissingMods.Should().Equal("author.missing");
        applied.Findings.Should().Contain(finding =>
            finding.Code == RimWorldDiagnosticCodes.ProfileMissingMod
            && finding.Severity == "warning"
            && finding.PackageId == "author.missing");
        ReadActiveIds(workspace).Should().Contain("author.missing");
    }

    [Fact]
    public void ProfileApplyAcceptsAnAlternativeDependency()
    {
        var game = _tree.CreateGame();
        var dependent = _tree.CreateRawMod(
            "Dependent",
            """
            <ModMetaData>
              <name>Dependent</name><author>Test Author</author>
              <packageId>dependent.mod</packageId>
              <modDependencies>
                <li>
                  <packageId>dep.primary</packageId>
                  <alternativePackageIds><li>dep.alternative</li></alternativePackageIds>
                </li>
              </modDependencies>
            </ModMetaData>
            """);
        dependent.Should().Contain(Path.Combine("Mods", "Dependent"));
        _tree.CreateMod(game, "Alternative", "dep.alternative");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(
            config, ["ludeon.rimworld", "dependent.mod", "dep.alternative"]);
        var workspace = Workspace(game, config);
        workspace.Profiles.Save(
            new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                "alternative",
                "1.6",
                DateTimeOffset.UtcNow,
                ["ludeon.rimworld", "dependent.mod", "dep.alternative"]),
            overwrite: false);

        var applied = workspace.ApplyProfile("alternative");

        applied.Findings.Should().NotContain(finding =>
            finding.Code == RimWorldDiagnosticCodes.ProfileMissingDependency
            || finding.Code == RimWorldDiagnosticCodes.ProfileDependencyNotEnabled);
        ReadActiveIds(workspace).Should().Contain("dep.alternative");
    }

    [Fact]
    public void ProfileApplyRefusesAnUnsatisfiedDependencyBeforeWriting()
    {
        var game = _tree.CreateGame();
        _tree.CreateRawMod(
            "Dependent",
            """
            <ModMetaData>
              <name>Dependent</name><author>Test Author</author>
              <packageId>dependent.mod</packageId>
              <modDependencies>
                <li><packageId>dep.primary</packageId></li>
              </modDependencies>
            </ModMetaData>
            """);
        var config = _tree.Combine("config");
        var modsConfig = _tree.WriteModsConfig(
            config, ["ludeon.rimworld", "dependent.mod"]);
        var workspace = Workspace(game, config);
        workspace.Profiles.Save(
            new RimWorldProfile(
                RimWorldProfile.CurrentSchemaVersion,
                "missing-dep",
                "1.6",
                DateTimeOffset.UtcNow,
                ["ludeon.rimworld", "dependent.mod"]),
            overwrite: false);
        var before = File.ReadAllBytes(modsConfig);

        var apply = () => workspace.ApplyProfile("missing-dep");

        apply.Should().Throw<InvalidOperationException>()
            .WithMessage("*profile-missing-dependency*dep.primary*");
        File.ReadAllBytes(modsConfig).Should().Equal(before);
    }

    [Fact]
    public async Task ExportingAModsConfigWritesTheInstalledKnownExpansions()
    {
        var game = _tree.CreateGame();
        _tree.CreateOfficial(game, "Royalty", "ludeon.rimworld.royalty");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["ludeon.rimworld"]);
        var workspace = Workspace(game, config);
        workspace.SaveProfile("vanilla", overwrite: false);
        var destination = _tree.Combine("export", "ModsConfig.xml");

        await workspace.ExportProfileAsync("vanilla", destination);

        var document = System.Xml.Linq.XDocument.Load(destination);
        document.Root!.Element("knownExpansions")!
            .Elements("li")
            .Select(element => element.Value)
            .Should().BeEquivalentTo("ludeon.rimworld", "ludeon.rimworld.royalty");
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

    private sealed class RecordingHandoff : Re.Platform.IExternalHandoff
    {
        public List<Re.Platform.ExternalHandoffRequest> Requests { get; } = [];

        public Task<Re.Platform.ExternalHandoffResult> HandoffAsync(
            Re.Platform.ExternalHandoffRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new Re.Platform.ExternalHandoffResult(true, ProcessId: 42));
        }
    }
}
