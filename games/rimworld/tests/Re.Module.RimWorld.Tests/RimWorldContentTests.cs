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

        var status = await new RimWorldGameStatus(workspace).InspectAsync(CancellationToken.None);

        status.Next.Should().Contain("mods sort --apply");
        status.NextCommand.Should().NotBeNull();
        status.NextCommand!.Route.Should().Be("rimworld mods sort");
        status.NextCommand.Arguments.Should().Equal("--apply");
        status.SelectedIdentity.Should().BeNull();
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
