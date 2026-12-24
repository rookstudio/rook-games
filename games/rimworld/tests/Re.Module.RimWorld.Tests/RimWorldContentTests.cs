using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Kernel;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>The game contribution must publish a typed next step from the workspace's own status,
/// and the content adapter must expose the one install's installed mods, search only that local
/// catalog, preview the exact active closure and mutate it through the same journal-backed paths
/// the commands use.</summary>
public sealed class RimWorldContentTests
{
    [Fact]
    public async Task StatusPublishesTypedNextFromTheWorkspaceStep()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta", dependencies: ["author.alpha"]);
        fixture.WriteConfig(["author.beta", "author.alpha"]);
        var workspace = Workspace(fixture);
        workspace.SaveProfile("demo", overwrite: false);

        var status = await new RimWorldGameStatus(workspace).InspectAsync(CancellationToken.None);

        status.Next.Should().Contain("mods sort --apply");
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("rimworld mods sort");
        status.NextCommand.Arguments.Should().Equal("--apply");
        status.SelectedIdentity.Should().BeNull();
        status.Targets.Should().Contain(target =>
            target.Id == "install"
            && target.HasCapability(GameTargetCapabilities.Content));
        status.Targets.Should().Contain(target =>
            target.Id == "active"
            && target.HasCapability(GameTargetCapabilities.Share)
            && target.HasCapability(GameTargetCapabilities.Backup));
        foreach (var id in new[] { "install", "active" })
        {
            var target = status.Targets.Single(item => item.Id == id);
            target.Facts["launch.kind"].Should().Be(RimWorldSubject.Kind);
            target.Facts["launch.subject"].Should().Be(RimWorldSubject.InstallId);
            target.HasCapability(GameTargetCapabilities.Launch).Should().BeTrue();
        }
        var profile = status.Targets.Single(target => target.Id == "demo");
        profile.Kind.Should().Be(GameTargetKind.Profile);
        profile.Facts.Should().NotContainKey("launch.kind");
        profile.Facts.Should().NotContainKey("launch.subject");
    }

    [Fact]
    public async Task MissingInstallPublishesTheSetupRouteAndNoInventedIdentity()
    {
        using var fixture = new RimWorldFixture();
        var workspace = new RimWorldWorkspace(
            fixture.Paths.Data,
            environmentGameDir: Path.Combine(fixture.Root, "missing-game"),
            environmentConfigDir: fixture.GameConfig,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: Path.Combine(fixture.Root, "home"));

        var status = await new RimWorldGameStatus(workspace).InspectAsync();

        status.Ready.Should().BeFalse();
        status.SelectedIdentity.Should().BeNull();
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("rimworld setup");
        status.NextCommand.Arguments.Should().Equal("--game-dir", "<path>");
        status.Targets.Should().OnlyContain(target =>
            !target.Facts.ContainsKey("launch.kind")
            && !target.Facts.ContainsKey("launch.subject"));
    }

    [Fact]
    public async Task ARunningGameHasProseAdviceWithoutATypedCommand()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture, running: true);

        var status = await new RimWorldGameStatus(workspace).InspectAsync();

        status.Next.Should().Contain("Close RimWorld");
        status.NextCommand.Should().BeNull();
    }

    [Fact]
    public async Task ListsTheSingleInstallAndItsInstalledMods()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha", name: "Alpha");
        fixture.CreateMod("Beta", "author.beta", name: "Beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var profiles = await content.ListProfilesAsync();

        var profile = profiles.Should().ContainSingle().Subject;
        profile.GameId.Should().Be(RimWorldGameStatus.EcosystemId);
        profile.InstanceId.Should().Be(ContentInstanceIds.Single);
        profile.GameVersion.Should().Be("1.6");
        profile.Entries.Select(entry => entry.Id).Should().BeEquivalentTo(
            "ludeon.rimworld", "author.alpha", "author.beta");
        profile.Entries.Single(entry => entry.Id == "author.alpha").Enabled.Should().BeTrue();
        profile.Entries.Single(entry => entry.Id == "author.beta").Enabled.Should().BeFalse();
        profile.Policy.CheckUpdates.Should().BeFalse();
    }

    [Fact]
    public async Task SearchCoversOnlyInstalledMods()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha", name: "Alpha");
        fixture.CreateMod("Beta", "author.beta", name: "Beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var matches = await content.SearchAsync(
            new ContentQuery(ContentInstanceIds.Single, "beta"));
        matches.Should().ContainSingle().Which.Id.Should().Be("author.beta");

        (await content.SearchAsync(new ContentQuery("other", "beta"))).Should().BeEmpty();
        (await content.SearchAsync(new ContentQuery(
            ContentInstanceIds.Single, string.Empty, ContentKinds.ResourcePack))).Should().BeEmpty();
        (await content.SearchAsync(new ContentQuery(ContentInstanceIds.Single, "alpha")
        {
            Source = "curseforge",
        })).Should().BeEmpty();
    }

    [Fact]
    public async Task ResolvePreviewsTheExactSortedClosure()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta", dependencies: ["author.alpha"]);
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("author.beta")]));

        resolution.CanApply.Should().BeTrue();
        resolution.Conflicts.Should().BeEmpty();
        resolution.Packages.Select(package => package.Id).Should().Equal(
            "ludeon.rimworld", "author.alpha", "author.beta");
        resolution.Packages.Should().OnlyContain(package => package.Kind == ContentKinds.Mod);
    }

    [Fact]
    public async Task ResolveRefusesASelectionThatIsNotInstalled()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("author.missing")]));

        resolution.CanApply.Should().BeFalse();
        resolution.Conflicts.Should().Contain(conflict =>
            conflict.PackageId == "author.missing" && conflict.Kind == "missing");
        resolution.Next.Should().Be("rl rimworld mods validate");
    }

    [Fact]
    public async Task ApplyRefusesWithoutConfirmationBeforeAnyEffect()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var workspace = Workspace(fixture);
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        var content = new RimWorldContentGame(workspace);

        var refusal = await FluentActions.Awaiting(() => content.ApplyAsync(
                new ContentApplyRequest(
                    ContentInstanceIds.Single,
                    [new ContentSelection("author.alpha", Enabled: false)]),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();

        refusal.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
    }

    [Fact]
    public async Task ApplyRefusesAnUnresolvableSelectionBeforeAnyEffect()
    {
        using var fixture = new RimWorldFixture();
        fixture.WriteConfig(["ludeon.rimworld"]);
        var workspace = Workspace(fixture);
        var before = File.ReadAllBytes(fixture.ModsConfigPath);
        var content = new RimWorldContentGame(workspace);

        var refusal = await FluentActions.Awaiting(() => content.ApplyAsync(
                new ContentApplyRequest(
                    ContentInstanceIds.Single,
                    [new ContentSelection("author.missing")],
                    Confirmed: true),
                progress: null))
            .Should().ThrowAsync<ContentCapabilityException>();

        refusal.Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
    }

    [Fact]
    public async Task ApplyEnablesThroughTheJournalAndReturnsTheExactClosure()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta", dependencies: ["author.alpha"]);
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var workspace = Workspace(fixture);
        var content = new RimWorldContentGame(workspace);
        var progress = new ProgressCapture();

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                ContentInstanceIds.Single,
                [new ContentSelection("author.beta")],
                Confirmed: true),
            progress);

        result.Applied.Should().BeTrue();
        result.Packages.Select(package => package.Id).Should().Equal(
            "ludeon.rimworld", "author.alpha", "author.beta");
        result.Next.Should().Be("rl rimworld play --allow-launch");
        result.NextCommand.Should().NotBeNull();
        result.NextCommand!.Route.Should().Be("rimworld play");
        result.NextCommand.Arguments.Should().Equal("--allow-launch");
        ReadActive(fixture.ModsConfigPath).Should().Equal(
            "ludeon.rimworld", "author.alpha", "author.beta");
        progress.Reports.Select(report => report.Stage).Should().ContainInOrder(
            ContentApplyStages.Resolve,
            ContentApplyStages.Write,
            ContentApplyStages.Verify,
            ContentApplyStages.Complete);
    }

    [Fact]
    public async Task ApplyDisablesAndWritesTheRemainingClosure()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha", "author.beta"]);
        var workspace = Workspace(fixture);
        var content = new RimWorldContentGame(workspace);

        var result = await content.ApplyAsync(
            new ContentApplyRequest(
                ContentInstanceIds.Single,
                [new ContentSelection("author.beta", Enabled: false)],
                Confirmed: true),
            progress: null);

        result.Applied.Should().BeTrue();
        result.Packages.Select(package => package.Id).Should().Equal(
            "ludeon.rimworld", "author.alpha");
        ReadActive(fixture.ModsConfigPath).Should().Equal("ludeon.rimworld", "author.alpha");
    }

    [Fact]
    public async Task ContentEditDeclaresAllThreeEdits()
    {
        using var fixture = new RimWorldFixture();
        var content = new RimWorldContentGame(Workspace(fixture));

        content.Edits.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: true));
    }

    [Fact]
    public async Task SetEnabledRoundTripsTheActiveListIntoTheProfile()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var unconfirmed = () => content.SetEnabledAsync(new ContentToggleRequest(
            ContentInstanceIds.Single, ["author.beta"], true));
        (await FluentActions.Awaiting(unconfirmed)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        ReadActive(fixture.ModsConfigPath).Should().Equal("ludeon.rimworld", "author.alpha");

        var updated = await content.SetEnabledAsync(new ContentToggleRequest(
            ContentInstanceIds.Single, ["author.beta"], true, Confirmed: true));

        updated.Entries.Single(entry => entry.Id == "author.beta").Enabled.Should().BeTrue();
        updated.Entries.Single(entry => entry.Id == "author.alpha").Order.Should().Be(1);
        updated.Entries.Single(entry => entry.Id == "author.beta").Order.Should().Be(2);
        updated.Edit.Should().Be(new ContentEditView(Enabled: true, Order: true, Sort: true));
        ReadActive(fixture.ModsConfigPath).Should().Equal(
            "ludeon.rimworld", "author.alpha", "author.beta");
    }

    [Fact]
    public async Task ReorderWritesExactlyTheRequestedSequence()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha", "author.beta"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var updated = await content.ReorderAsync(new ContentOrderRequest(
            ContentInstanceIds.Single,
            ["author.beta", "author.alpha", "ludeon.rimworld"],
            Confirmed: true));

        ReadActive(fixture.ModsConfigPath).Should().Equal(
            "author.beta", "author.alpha", "ludeon.rimworld");
        updated.Entries.Single(entry => entry.Id == "author.beta").Order.Should().Be(0);
        updated.Entries.Single(entry => entry.Id == "author.alpha").Order.Should().Be(1);
        updated.Entries.Single(entry => entry.Id == "ludeon.rimworld").Order.Should().Be(2);
    }

    [Fact]
    public async Task ReorderRefusesAnIncompleteInactiveOrInstalledSequence()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta");
        fixture.WriteConfig(["ludeon.rimworld", "author.alpha"]);
        var content = new RimWorldContentGame(Workspace(fixture));
        var before = File.ReadAllBytes(fixture.ModsConfigPath);

        var omitted = () => content.ReorderAsync(new ContentOrderRequest(
            ContentInstanceIds.Single, ["ludeon.rimworld"], Confirmed: true));
        (await FluentActions.Awaiting(omitted)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var inactive = () => content.ReorderAsync(new ContentOrderRequest(
            ContentInstanceIds.Single,
            ["ludeon.rimworld", "author.alpha", "author.beta"],
            Confirmed: true));
        (await FluentActions.Awaiting(inactive)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        var missing = () => content.ReorderAsync(new ContentOrderRequest(
            ContentInstanceIds.Single,
            ["ludeon.rimworld", "author.ghost"],
            Confirmed: true));
        (await FluentActions.Awaiting(missing)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

        File.ReadAllBytes(fixture.ModsConfigPath).Should().Equal(before);
    }

    [Fact]
    public async Task SortHonoursForceAndReportsRealConflicts()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Beta", "author.beta", dependencies: ["author.missing"]);
        fixture.WriteConfig(["ludeon.rimworld", "author.beta"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var profile = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        profile.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingMaster
            && conflict.PackageId == "author.beta");

        var refused = () => content.SortAsync(new ContentSortRequest(
            ContentInstanceIds.Single, Confirmed: true));
        (await FluentActions.Awaiting(refused)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        ReadActive(fixture.ModsConfigPath).Should().Equal("ludeon.rimworld", "author.beta");

        var forced = await content.SortAsync(new ContentSortRequest(
            ContentInstanceIds.Single, Confirmed: true, Force: true));

        forced.Entries.Single(entry => entry.Id == "author.beta").Order.Should().Be(1);
        ReadActive(fixture.ModsConfigPath).Should().Equal("ludeon.rimworld", "author.beta");
    }

    [Fact]
    public async Task ResolveReportsADanglingForcedReferenceAsNeutralMissingReference()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateRawMod(
            "Forced",
            """
            <ModMetaData>
              <name>Forced</name><author>Test Author</author>
              <packageId>author.forced</packageId>
              <forceLoadAfter><li>ghost.mod</li></forceLoadAfter>
            </ModMetaData>
            """);
        fixture.WriteConfig(["ludeon.rimworld", "author.forced"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("author.forced")]));

        resolution.CanApply.Should().BeFalse();
        resolution.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingReference
            && conflict.PackageId == "author.forced"
            && conflict.Message.Contains("ghost.mod"));
    }

    [Fact]
    public async Task ResolveKeepsASoftDanglingReferenceAsAWarning()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateRawMod(
            "Soft",
            """
            <ModMetaData>
              <name>Soft</name><author>Test Author</author>
              <packageId>author.soft</packageId>
              <loadAfter><li>ghost.mod</li></loadAfter>
            </ModMetaData>
            """);
        fixture.WriteConfig(["ludeon.rimworld", "author.soft"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single,
            [new ContentSelection("author.soft")]));

        resolution.CanApply.Should().BeTrue();
        resolution.Conflicts.Should().NotContain(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingReference);
        resolution.Warnings.Should().Contain(warning => warning.Contains("ghost.mod"));
    }

    [Fact]
    public async Task ResolveReportsCatalogDuplicatesWithTheNeutralDuplicateKind()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("DupA", "author.dup");
        fixture.CreateMod("DupB", "author.dup");
        fixture.WriteConfig(["ludeon.rimworld", "author.dup"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single, []));

        resolution.CanApply.Should().BeFalse();
        resolution.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.Duplicate
            && conflict.PackageId == "author.dup");
    }

    [Fact]
    public async Task ResolveCarriesCatalogScanFindingsAsWarnings()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateRawMod("Broken", "<ModMetaData><name>Broken");
        fixture.WriteConfig(["ludeon.rimworld"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var resolution = await content.ResolveAsync(new ContentPlanRequest(
            ContentInstanceIds.Single, []));

        resolution.Warnings.Should().Contain(warning =>
            warning.Contains("Broken", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GameStatusPublishesTheConflictKindMapForEveryRimWorldCode()
    {
        using var fixture = new RimWorldFixture();
        var game = new RimWorldGameStatus(Workspace(fixture));
        var source = game.Should().BeAssignableTo<IContentConflictKindSource>().Subject;

        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.MissingDependency)
            .Should().Be(ContentSortConflictKinds.MissingMaster);
        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.MissingActiveMod)
            .Should().Be(ContentSortConflictKinds.MissingMaster);
        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.MissingReference)
            .Should().Be(ContentSortConflictKinds.MissingReference);
        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.DuplicatePackageId)
            .Should().Be(ContentSortConflictKinds.Duplicate);
        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.Cycle)
            .Should().Be(ContentSortConflictKinds.Cycle);
        source.ConflictKindMap.Map(RimWorldDiagnosticCodes.Incompatible)
            .Should().Be(ContentSortConflictKinds.Incompatible);

        foreach (var field in typeof(RimWorldDiagnosticCodes)
            .GetFields(System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.Static))
        {
            var code = (string)field.GetValue(null)!;
            source.ConflictKindMap.TryMap(code, out var kind).Should().BeTrue(code);
            ContentSortConflictKinds.IsKnown(kind).Should().BeTrue(code);
        }
    }

    [Fact]
    public async Task IncompatibleModsSurfaceAsNeutralIncompatibleConflicts()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("EnemyA", "a.enemy", incompatible: ["b.enemy"]);
        fixture.CreateMod("EnemyB", "b.enemy", incompatible: ["a.enemy"]);
        fixture.WriteConfig(["ludeon.rimworld", "a.enemy", "b.enemy"]);
        var content = new RimWorldContentGame(Workspace(fixture));

        var profile = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;

        profile.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.Incompatible
            && conflict.Message.Contains("a.enemy")
            && conflict.Message.Contains("b.enemy"));
    }

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture, bool running = false)
    {
        var workspace = new RimWorldWorkspace(
            fixture.Paths.Data,
            environmentGameDir: fixture.Game,
            environmentConfigDir: fixture.GameConfig,
            isGameRunning: () => running,
            platform: RimWorldPlatform.Linux,
            home: Path.Combine(fixture.Root, "home"));
        workspace.Bind(new RimWorldKernelJournal(
            new RimWorldStorage(workspace),
            new KernelWorkspace(Path.Combine(fixture.Root, "kernel"))));
        return workspace;
    }

    private static IReadOnlyList<string> ReadActive(string path)
    {
        var document = System.Xml.Linq.XDocument.Load(path);
        return document.Root!
            .Element("activeMods")!
            .Elements("li")
            .Select(element => element.Value)
            .ToArray();
    }

    private sealed class ProgressCapture : IProgress<ContentApplyProgress>
    {
        public List<ContentApplyProgress> Reports { get; } = [];

        public void Report(ContentApplyProgress value) => Reports.Add(value);
    }

    [Fact]
    public async Task TheGameContributionCarriesTheContentUpdateCapability()
    {
        using var fixture = new RimWorldFixture();
        var workspace = Workspace(fixture);

        var status = new RimWorldGameStatus(
            workspace,
            new RimWorldContentGame(workspace),
            new RimWorldContentUpdateGame(workspace));
        var update = status.Should().BeAssignableTo<IContentUpdate>().Subject;

        var check = await update.CheckAsync(null);

        check.GameId.Should().Be("eco:rimworld");
        check.InstanceId.Should().Be(ContentInstanceIds.Single);
        check.Available.Should().BeFalse();
        check.Summary.Should().Contain("No Workshop content");

        var unconfirmed = () => update.ApplyAsync(
            new ContentUpdateApplyRequest("eco:rimworld"));
        await unconfirmed.Should().ThrowAsync<ContentUpdateException>()
            .Where(exception => exception.Code == ContentUpdateErrorCodes.ConfirmationRequired);
    }

    [Fact]
    public async Task EnablingAModEnablesItsInstalledDependency()
    {
        using var fixture = new RimWorldFixture();
        fixture.CreateMod("Alpha", "author.alpha");
        fixture.CreateMod("Beta", "author.beta", dependencies: ["author.alpha"]);
        fixture.WriteConfig(["author.beta"]);
        var workspace = Workspace(fixture);
        var content = new RimWorldContentGame(workspace);

        var plan = await content.ResolveAsync(
            new ContentPlanRequest(
                ContentInstanceIds.Single,
                [new ContentSelection("author.beta", Enabled: true)]));

        // The dependency is installed, so the plan enables the chain instead of reporting a
        // missing dependency the command could have satisfied.
        plan.Conflicts.Should().BeEmpty();
        plan.CanApply.Should().BeTrue();
        plan.Packages.Select(package => package.Id)
            .Should().Contain(["author.alpha", "author.beta"]);
        plan.Warnings.Should().Contain(warning =>
            warning.Contains("author.alpha", StringComparison.Ordinal));
    }
}
