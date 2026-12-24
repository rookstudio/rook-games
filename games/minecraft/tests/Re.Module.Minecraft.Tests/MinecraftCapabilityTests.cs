using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Mods;
using Re.Module.Sdk;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft.Tests;

/// <summary>The same game contribution exposes save roots and a content profile through the
/// capability interfaces; the platform does not need a second registration or a second identity.</summary>
public sealed class MinecraftCapabilityTests
{
    [Fact]
    public async Task GameContributionExposesSaveRootsAndContentProfile()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);

        var saves = game.Should().BeAssignableTo<ISaveGame>().Subject;
        var set = await saves.GetAsync(instanceId);
        set.Should().NotBeNull();
        set!.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        set.InstanceId.Should().Be(instanceId);
        set.GameVersion.Should().Be("1.20.1");
        set.Roots.Should().HaveCount(5);
        set.Roots.Should().OnlyContain(root => Path.IsPathFullyQualified(root.Path));
        set.Roots.Select(root => root.Id).Should().OnlyHaveUniqueItems();
        (await saves.GetAsync("missing")).Should().BeNull();

        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = new ResolvedModLock(
                    1,
                    [new ModPin(Artifact())],
                    new ModGenerationRecipe("generation", [])),
            });

        game.Should().BeAssignableTo<IContentDeployment>();
        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var profiles = await content.ListProfilesAsync();
        var profile = profiles.Should().ContainSingle().Subject;
        profile.GameId.Should().Be(MinecraftPlugin.EcosystemId);
        profile.InstanceId.Should().Be(instanceId);
        profile.Policy.Pack.Should().Be(ContentVersionPolicies.Exact);
        profile.Entries.Should().ContainSingle(entry =>
            entry.Id == "modrinth:sodium"
            && entry.Version == "0.5.0"
            && entry.Kind == ContentKinds.Mod
            && entry.Enabled);
        profile.Sources.Should().NotBeEmpty();

        var current = await content.ResolveAsync(new ContentPlanRequest(instanceId, []));
        current.CanApply.Should().BeTrue();
        current.Packages.Should().ContainSingle(package =>
            package.Id == "modrinth:sodium" && package.Version == "0.5.0");

        var exactWithoutVersion = await content.ResolveAsync(
            new ContentPlanRequest(
                instanceId,
                [new ContentSelection("modrinth:sodium")],
                ContentVersionPolicies.Exact));
        exactWithoutVersion.CanApply.Should().BeFalse();
        exactWithoutVersion.Conflicts.Should().ContainSingle(conflict =>
            conflict.Kind == ContentSortConflictKinds.Missing
            && conflict.Message.Contains("exact policy", StringComparison.Ordinal));

        var missing = await content.ResolveAsync(new ContentPlanRequest("missing", []));
        missing.CanApply.Should().BeFalse();
        missing.Conflicts.Should().ContainSingle(conflict =>
            conflict.Kind == ContentSortConflictKinds.MissingMaster);

        var noInstanceContext = await content.SearchAsync(new ContentQuery(null, "sodium"));
        noInstanceContext.Should().BeEmpty();
    }

    [Fact]
    public async Task WorkspaceLayoutMatchesMinecraftMatrix()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var status = await game.InspectAsync();
        var workspace = status.Capabilities.Workspace;
        workspace.Should().NotBeNull();
        var layout = workspace!;
        layout.HomeTitle.Should().Be("Instances");
        layout.TargetKind.Should().Be(GameTargetKind.Instance);
        layout.Shelf.Should().Be(GameShelfStyle.Tiles);
        layout.Emblem.Should().Be(GameEmblemStyle.Terrain);
        layout.Pages.Should().Equal(
            GameWorkspacePage.Targets,
            GameWorkspacePage.Content,
            GameWorkspacePage.Extensions,
            GameWorkspacePage.Advanced);
        layout.Groupings.Select(grouping => grouping.Title)
            .Should().Equal("Groups", "Version", "Loader");
        layout.Groupings.Select(grouping => grouping.Key)
            .Should().Equal("group", "$version", "loaderName");
        layout.SubtitleKeys.Should().Equal("loaderName", "$version");

        var fields = layout.CreateFields;
        fields.Select(field => field.Key)
            .Should().Equal("group", "version", "loaderUid", "loaderVersion");
        var group = fields[0];
        group.Required.Should().BeFalse();
        group.Choices.Should().BeNull();
        group.WhenSet.Should().BeNull();
        group.SeedKey.Should().Be(MinecraftLauncherView.GroupFact);
        var version = fields[1];
        version.Required.Should().BeTrue();
        version.Choices.Should().BeNull();
        version.SeedKey.Should().Be("$version");
        var loader = fields[2];
        loader.Required.Should().BeFalse();
        loader.EmptyLabel.Should().Be("Vanilla");
        loader.WhenSet.Should().BeNull();
        loader.SeedKey.Should().Be(MinecraftLauncherView.LoaderUidFact);
        loader.Choices.Should().NotBeNull();
        var choices = loader.Choices!;
        choices.Should().ContainKey(WellKnownUids.Fabric)
            .WhoseValue.Should().Be("Fabric");
        choices.Should().ContainKey(WellKnownUids.Quilt)
            .WhoseValue.Should().Be("Quilt");
        choices.Should().ContainKey(WellKnownUids.Forge)
            .WhoseValue.Should().Be("Forge");
        choices.Should().ContainKey(WellKnownUids.NeoForge)
            .WhoseValue.Should().Be("NeoForge");
        choices.Should().ContainKey(WellKnownUids.LiteLoader)
            .WhoseValue.Should().Be("LiteLoader");
        choices.Should().NotContainValue("Vanilla");
        var loaderVersion = fields[3];
        loaderVersion.Required.Should().BeTrue();
        loaderVersion.WhenSet.Should().Be("loaderUid");
        loaderVersion.SeedKey.Should().Be(MinecraftLauncherView.LoaderVersionFact);
        loaderVersion.Choices.Should().BeNull();
    }

    [Theory]
    [InlineData(WellKnownUids.Fabric, "0.16.9")]
    [InlineData(WellKnownUids.Quilt, "0.26.4")]
    [InlineData(WellKnownUids.Forge, "47.2.0")]
    [InlineData(WellKnownUids.NeoForge, "21.1.0")]
    [InlineData(WellKnownUids.LiteLoader, "1.0.0")]
    [InlineData(null, null)]
    public async Task CreationFieldsSeedLoaderFactsPerLoaderAndVanilla(
        string? loaderUid,
        string? loaderVersion)
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();
        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "1.21.4",
            ["group"] = "Friends",
        };
        if (loaderUid is not null)
        {
            options["loaderUid"] = loaderUid;
            options["loaderVersion"] = loaderVersion!;
        }
        var created = await ((IGameTargetLifecycle)game).CreateTargetAsync(
            new GameTargetCreateRequest("Seed Target", GameTargetKind.Instance, options));
        var status = await game.InspectAsync();
        var target = status.Targets.Single(candidate => candidate.Id == created.Id);
        var fields = status.Capabilities.Workspace!.CreateFields
            .ToDictionary(field => field.Key, StringComparer.Ordinal);

        fields["group"].SeedKey.Should().Be("group");
        target.Facts["group"].Should().Be("Friends");
        fields["version"].SeedKey.Should().Be("$version");
        target.Version.Should().Be("1.21.4");
        fields["loaderUid"].SeedKey.Should().Be("loaderUid");
        fields["loaderVersion"].SeedKey.Should().Be("loaderVersion");
        if (loaderUid is null)
        {
            target.Facts.Should().NotContainKey("loaderUid");
            target.Facts.Should().NotContainKey("loaderVersion");
            target.Facts["loaderName"].Should().Be("Vanilla");
            fields["loaderUid"].Choices!.Should().NotContainKey("vanilla");
        }
        else
        {
            target.Facts["loaderUid"].Should().Be(loaderUid);
            target.Facts["loaderVersion"].Should().Be(loaderVersion);
            target.Facts["loaderUid"].Should().NotBe(target.Facts["loaderName"]);
            fields["loaderUid"].Choices!.Should().ContainKey(loaderUid);
        }
    }

    [Fact]
    public async Task ContributionDeclaresTruthfulCapabilitiesSourceAndConflictMap()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);

        var status = await game.InspectAsync();
        status.Capabilities.ContributesInstances.Should().BeTrue();
        status.Capabilities.UsesAccounts.Should().BeTrue();
        status.Capabilities.HasMods.Should().BeTrue();
        status.Capabilities.ManagesInstall.Should().BeTrue();
        status.Capabilities.CanLaunch.Should().BeTrue();
        status.Capabilities.SupervisesProcess.Should().BeTrue();
        status.Capabilities.ExternalStores.Should().BeEmpty();
        (game is IExternalStoreGame).Should().BeFalse();

        status.Source.Should().Be(GameCardSources.Module);
        status.Kind.Should().Be(ModuleKinds.Game);
        status.OwningStore.Should().BeNull();
        status.ExternalIdentity.Should().BeNull();

        var source = game.Should().BeAssignableTo<IContentConflictKindSource>().Subject;
        source.ConflictKindMap.Aliases.Keys.Should().BeEquivalentTo(
            MinecraftContentGame.ConflictInvalidPackage,
            MinecraftContentGame.ConflictMissingVersion,
            MinecraftContentGame.ConflictInstance,
            MinecraftContentGame.ConflictResolution,
            MinecraftContentGame.ConflictMissing,
            MinecraftContentGame.ConflictIncompatible,
            MinecraftContentGame.ConflictCycle,
            MinecraftContentGame.ConflictDuplicate);
        source.ConflictKindMap.Aliases.Values.Should()
            .OnlyContain(kind => ContentSortConflictKinds.IsKnown(kind));
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictInvalidPackage)
            .Should().Be(ContentSortConflictKinds.Other);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictMissingVersion)
            .Should().Be(ContentSortConflictKinds.Missing);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictInstance)
            .Should().Be(ContentSortConflictKinds.MissingMaster);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictResolution)
            .Should().Be(ContentSortConflictKinds.Other);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictMissing)
            .Should().Be(ContentSortConflictKinds.Missing);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictIncompatible)
            .Should().Be(ContentSortConflictKinds.Incompatible);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictCycle)
            .Should().Be(ContentSortConflictKinds.Cycle);
        source.ConflictKindMap.Map(MinecraftContentGame.ConflictDuplicate)
            .Should().Be(ContentSortConflictKinds.Duplicate);

        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var unsupported = await content.ResolveAsync(
            new ContentPlanRequest("missing", [new ContentSelection("no-provider")]));
        unsupported.Conflicts.Should().Contain(conflict =>
            conflict.Kind == ContentSortConflictKinds.Other);
    }

    [Fact]
    public async Task ContentApplyRefusesWithoutConsentAndReturnsTheExactActiveClosure()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var apply = game.Should().BeAssignableTo<IContentApply>().Subject;
        var request = new ContentApplyRequest(
            instanceId,
            [new ContentSelection("modrinth:sodium")],
            AllowDownload: true);

        var noConfirmation = () => apply.ApplyAsync(request, progress: null);
        var refused = await noConfirmation.Should()
            .ThrowAsync<ContentCapabilityException>();
        refused.Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        fixture.Http.Requests.Should().BeEmpty();

        var noDownload = () => apply.ApplyAsync(
            request with { AllowDownload = false, Confirmed = true },
            progress: null);
        var network = await noDownload.Should()
            .ThrowAsync<ContentCapabilityException>();
        network.Which.Code.Should().Be(ContentErrorCodes.DownloadNotAllowed);
        fixture.Http.Requests.Should().BeEmpty();

        var exactWithoutVersion = () => apply.ApplyAsync(
            new ContentApplyRequest(
                instanceId,
                [new ContentSelection("modrinth:sodium")],
                ContentVersionPolicies.Exact,
                AllowDownload: true,
                Confirmed: true),
            progress: null);
        var exact = await exactWithoutVersion.Should()
            .ThrowAsync<ContentCapabilityException>();
        exact.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        fixture.Http.Requests.Should().BeEmpty();

        var missing = () => apply.ApplyAsync(
            new ContentApplyRequest(
                "missing",
                [new ContentSelection("modrinth:sodium")],
                AllowDownload: true,
                Confirmed: true),
            progress: null);
        var noInstance = await missing.Should()
            .ThrowAsync<ContentCapabilityException>();
        noInstance.Which.Code.Should().Be(ContentErrorCodes.NoInstance);
        fixture.Http.Requests.Should().BeEmpty();

        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            new MinecraftModDesiredState
            {
                Requested =
                [
                    new RequestedModRoot("modrinth", "sodium"),
                    new RequestedModRoot("modrinth", "fabric-api"),
                ],
                Active = new ResolvedModLock(
                    1,
                    [
                        new ModPin(Artifact()),
                        new ModPin(Artifact("fabric-api", "file-2", "0.92.0")),
                    ],
                    new ModGenerationRecipe("generation", [])),
            });

        var progress = new CaptureContentProgress();
        var applied = await apply.ApplyAsync(
            request with { Confirmed = true },
            progress);

        applied.Applied.Should().BeTrue();
        applied.Packages.Select(package => package.Id).Should().Equal(
            "modrinth:fabric-api", "modrinth:sodium");
        applied.Packages.Should().OnlyContain(package => package.Kind == ContentKinds.Mod);
        applied.Next.Should().Be($"rl minecraft mod list {instanceId}");
        applied.NextCommand.Should().NotBeNull();
        applied.NextCommand!.Route.Should().Be("minecraft mod list");
        applied.NextCommand.Arguments.Should().Equal(instanceId);
        applied.NextCommand.ToCommandLine().Should().Be(applied.Next);
        progress.Values.Should().Contain(value => value.Stage == ContentApplyStages.Complete);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ContentEditDeclaresEnableOnlyAndRefusesOrdering()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var edit = game.Should().BeAssignableTo<IContentEdit>().Subject;

        edit.Edits.Should().Be(new ContentEditView(Enabled: true));

        var order = () => edit.ReorderAsync(
            new ContentOrderRequest(instanceId, ["modrinth:sodium"], Confirmed: true));
        (await FluentActions.Awaiting(order)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);

        var sort = () => edit.SortAsync(
            new ContentSortRequest(instanceId, Confirmed: true));
        (await FluentActions.Awaiting(sort)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
    }

    [Fact]
    public async Task SetEnabledRoundTripsTheProfileThroughTheDesiredState()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var entity = new EntityRef(MinecraftModDesiredState.ComponentId, instanceId);
        await fixture.Host.ModuleStore.SetAsync(
            entity,
            new MinecraftModDesiredState
            {
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = new ResolvedModLock(
                    1,
                    [new ModPin(Artifact())],
                    new ModGenerationRecipe("generation", [])),
            });

        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var edit = game.Should().BeAssignableTo<IContentEdit>().Subject;

        var unconfirmed = () => edit.SetEnabledAsync(
            new ContentToggleRequest(instanceId, ["modrinth:sodium"], false));
        (await FluentActions.Awaiting(unconfirmed)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);
        var untouched = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(entity);
        untouched!.Requested.Single().Enabled.Should().BeTrue(
            "a refusal happens before the desired state is written");

        var updated = await edit.SetEnabledAsync(
            new ContentToggleRequest(instanceId, ["modrinth:sodium"], false, Confirmed: true));

        updated.InstanceId.Should().Be(instanceId);
        updated.Entries.Single(entry => entry.Id == "modrinth:sodium").Enabled.Should().BeFalse();
        updated.Edit.Should().Be(new ContentEditView(Enabled: true));
        var state = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(entity);
        state!.Requested.Single().Enabled.Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty("a disable is a durable state change");
    }

    private sealed class CaptureContentProgress : IProgress<ContentApplyProgress>
    {
        public List<ContentApplyProgress> Values { get; } = [];

        public void Report(ContentApplyProgress value) => Values.Add(value);
    }

    private static ModArtifact Artifact(
        string projectId = "sodium",
        string fileId = "file-1",
        string version = "0.5.0") => new(
        "modrinth",
        projectId,
        fileId,
        version,
        new Uri($"https://example.invalid/{projectId}.jar"),
        new Uri($"https://example.invalid/project/{projectId}"),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = new string('a', 64),
        },
        ExactSize: 123,
        FileName: $"{projectId}.jar",
        Compatibility: new ModCompatibility(["1.20.1"], ["fabric"]),
        Dependencies: [],
        Rank: 0,
        DependencyClosureKnown: true);
}
