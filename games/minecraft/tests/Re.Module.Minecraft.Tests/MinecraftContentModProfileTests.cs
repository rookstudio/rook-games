using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The mod content profile publishes the resolved required dependency closure, marks
/// dependency- and pack-owned rows noneditable with ownership badges, reports only justified
/// disabled/required conflicts, and validates bulk toggles atomically before any state write.</summary>
public sealed class MinecraftContentModProfileTests
{
    [Fact]
    public async Task ProfilePublishesTransitiveRequiredDependenciesWithExactIdsAndBadges()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var root = Artifact(
            "root",
            "2.0.0",
            dependencies: [new ModDependency("modrinth", "middle", ModRelation.Required)]);
        var middle = Artifact(
            "middle",
            "1.5.0",
            dependencies: [new ModDependency("modrinth", "leaf", ModRelation.Required)]);
        var leaf = Artifact("leaf", "1.0.1");
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "root")],
                Active = Lock(1, root, middle, leaf),
            });

        var content = await ContentAsync(fixture);
        var profile = await ProfileAsync(content, instanceId);

        profile.Entries.Select(entry => entry.Id).Should().Equal(
            "modrinth:leaf", "modrinth:middle", "modrinth:root");
        var resolved = await content.ResolveAsync(new ContentPlanRequest(instanceId, []));
        resolved.CanApply.Should().BeTrue();
        resolved.Packages.Select(package => package.Id).Should().Equal(
            "modrinth:leaf", "modrinth:middle", "modrinth:root");
        var rootEntry = profile.Entries.Single(entry => entry.Id == "modrinth:root");
        rootEntry.Name.Should().Be("root");
        rootEntry.Version.Should().Be("2.0.0");
        rootEntry.Enabled.Should().BeTrue();
        rootEntry.Badge.Should().BeNull();
        rootEntry.Facts["editable"].Should().Be("true");
        rootEntry.Dependencies.Should().Equal("modrinth:middle");

        var middleEntry = profile.Entries.Single(entry => entry.Id == "modrinth:middle");
        middleEntry.Name.Should().Be("middle");
        middleEntry.Version.Should().Be("1.5.0");
        middleEntry.Enabled.Should().BeTrue();
        middleEntry.Badge.Should().NotBeNull();
        middleEntry.Badge!.Label.Should().Be(MinecraftContentGame.DependencyBadgeLabel);
        middleEntry.Badge.Description.Should().Contain("depend");
        middleEntry.Facts["editable"].Should().Be("false");
        middleEntry.Dependencies.Should().Equal("modrinth:leaf");

        var leafEntry = profile.Entries.Single(entry => entry.Id == "modrinth:leaf");
        leafEntry.Name.Should().Be("leaf");
        leafEntry.Version.Should().Be("1.0.1");
        leafEntry.Badge!.Label.Should().Be(MinecraftContentGame.DependencyBadgeLabel);
        leafEntry.Facts["editable"].Should().Be("false");
        leafEntry.Dependencies.Should().BeEmpty();

        var ids = profile.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
        profile.Entries.SelectMany(entry => entry.Dependencies)
            .Should().OnlyContain(id => ids.Contains(id));
        profile.Conflicts.Should().BeEmpty();
    }

    [Fact]
    public async Task ProfileMarksPackDownloadsNoneditableAndAvoidsDuplicateIds()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var shared = Artifact("shared", "1.0.0", fileName: "shared.jar");
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "shared")],
                Active = Lock(1, shared),
            });
        var recipe = new PackGenerationRecipe(
            "g1",
            [new PackComponentRoot("net.minecraft", "1.20.1")],
            [
                new PlannedPackDownload(
                    "mods/pack-mod.jar",
                    [new Uri("https://example.invalid/pack-mod.jar")],
                    "sha256:" + new string('b', 64),
                    321,
                    "123",
                    "456"),
                new PlannedPackDownload(
                    "mods/renamed.jar",
                    [new Uri("https://cdn.modrinth.com/data/Aa82c64E/versions/v1/original.jar")],
                    "sha256:" + new string('e', 64), 157),
                new PlannedPackDownload(
                    "mods/unrelated.jar",
                    [new Uri("https://example.invalid/data/Aa82c64E/versions/v1/original.jar")],
                    "sha256:" + new string('f', 64), 175),
                new PlannedPackDownload(
                    "mods/shared.jar",
                    [new Uri("https://example.invalid/shared.jar")],
                    "sha256:" + new string('c', 64),
                    111),
                new PlannedPackDownload(
                    "config/pack.cfg",
                    [new Uri("https://example.invalid/pack.cfg")],
                    "sha256:" + new string('d', 64),
                    12),
            ],
            []);
        var provenance = new PackProvenance(
            "mrpack",
            "pack-project",
            "1.2.3",
            "sha256:" + new string('a', 64),
            "Pack One");
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId),
            new MinecraftPackDesiredState
            {
                Revision = 1,
                ActiveGeneration = "g1",
                Generations = [new PackGenerationEntry("g1", provenance, recipe)],
            });
        await new MinecraftInstanceRegistry(fixture.Host.ModuleStore).SetPackAsync(
            instanceId,
            new MinecraftPackProvenance(
                provenance.Format,
                provenance.ProjectId,
                provenance.Version,
                provenance.Digest,
                provenance.Name));

        var game = fixture.Host.Games.Single();
        var profile = await ProfileAsync(
            game.Should().BeAssignableTo<IContentGame>().Subject, instanceId);

        profile.Entries.Select(entry => entry.Id).Should().OnlyHaveUniqueItems();
        var packEntry = profile.Entries.Single(entry => entry.Kind == ContentKinds.Modpack);
        packEntry.Name.Should().Be("Pack One");
        packEntry.Version.Should().Be("1.2.3");
        packEntry.Facts["editable"].Should().Be("false");
        packEntry.Facts["managedBy"].Should().Be("pack");
        packEntry.Facts["readOnlyReason"].Should().Be(MinecraftContentGame.PackReadOnlyReason);
        packEntry.Badge!.Label.Should().Be(MinecraftContentGame.PackBadgeLabel);
        packEntry.Badge.Description.Should().Contain("pack");

        var packMod = profile.Entries.Single(entry => entry.Id == "pack:mods/pack-mod.jar");
        packMod.Name.Should().Be("pack-mod");
        packMod.Version.Should().Be("456");
        packMod.Kind.Should().Be(ContentKinds.Mod);
        packMod.Source.Should().Be("pack");
        packMod.Enabled.Should().BeTrue();
        packMod.Facts["editable"].Should().Be("false");
        packMod.Facts["managedBy"].Should().Be("pack");
        packMod.Facts["readOnlyReason"].Should().Be(MinecraftContentGame.PackReadOnlyReason);
        packMod.Facts["provider"].Should().Be("curseforge");
        packMod.Facts["projectId"].Should().Be("123");
        packMod.Facts["catalogId"].Should().Be("curseforge:123");
        packMod.Facts["target"].Should().Be("mods/pack-mod.jar");
        packMod.Dependencies.Should().BeEmpty();
        packMod.Badge!.Label.Should().Be(MinecraftContentGame.PackBadgeLabel);
        packMod.Badge.Description.Should().Contain("pack");

        var renamed = profile.Entries.Single(entry => entry.Id == "pack:mods/renamed.jar");
        renamed.Facts["catalogId"].Should().Be("modrinth:Aa82c64E");
        renamed.Facts["projectUrl"].Should().Be("https://modrinth.com/project/Aa82c64E");
        profile.Entries.Single(entry => entry.Id == "pack:mods/unrelated.jar")
            .Facts.Should().NotContainKey("catalogId");
        profile.Entries.Should().NotContain(entry => entry.Id == "pack:mods/shared.jar");
        profile.Entries.Should().Contain(entry => entry.Id == "modrinth:shared");
        profile.Conflicts.Should().BeEmpty();

        var edit = game.Should().BeAssignableTo<IContentEdit>().Subject;
        var refuse = () => edit.SetEnabledAsync(new ContentToggleRequest(
            instanceId, ["pack:mods/pack-mod.jar"], Enabled: false, Confirmed: true));
        var refusal = await FluentActions.Awaiting(refuse)
            .Should().ThrowAsync<ContentCapabilityException>();
        refusal.Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
        var after = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId));
        after!.Requested.Single().Enabled.Should().BeTrue();
        after.Pending.Should().BeNull();
    }

    [Fact]
    public async Task InstalledModEntriesExposeCatalogMatchesDisplayFactsAndDependencyReason()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var root = Artifact(
            "sodium",
            "0.5.11",
            fileName: "sodium-fabric-0.5.11.jar",
            dependencies: [new ModDependency("modrinth", "library", ModRelation.Required)],
            title: "Sodium",
            displayName: "Sodium 0.5.11",
            author: "CaffeineMC",
            downloads: 4200000,
            description: "Renderer optimization");
        var library = Artifact(
            "library",
            "1.2.0",
            fileName: "lib.jar",
            displayName: "Library 1.2",
            author: "Lib Author",
            downloads: 99,
            description: "Shared library",
            projectUrl: "https://evil.example/project/library");
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "sodium")],
                Active = Lock(1, root, library),
            });

        var profile = await ProfileAsync(await ContentAsync(fixture), instanceId);

        var rootEntry = profile.Entries.Single(entry => entry.Id == "modrinth:sodium");
        rootEntry.Name.Should().Be("Sodium");
        rootEntry.Facts["catalogId"].Should().Be("modrinth:sodium");
        rootEntry.Facts["author"].Should().Be("CaffeineMC");
        rootEntry.Facts["downloads"].Should().Be("4200000");
        rootEntry.Facts["size"].Should().Be("123");
        rootEntry.Facts["description"].Should().Be("Renderer optimization");
        rootEntry.Facts["projectUrl"].Should().Be("https://modrinth.com/project/sodium");
        rootEntry.Facts["editable"].Should().Be("true");

        var libraryEntry = profile.Entries.Single(entry => entry.Id == "modrinth:library");
        libraryEntry.Name.Should().Be("Library 1.2");
        libraryEntry.Facts["catalogId"].Should().Be("modrinth:library");
        libraryEntry.Facts["managedBy"].Should().Be("dependency");
        libraryEntry.Facts["readOnlyReason"]
            .Should().Be(MinecraftContentGame.DependencyReadOnlyReason);
        libraryEntry.Facts["author"].Should().Be("Lib Author");
        libraryEntry.Facts["downloads"].Should().Be("99");
        libraryEntry.Facts["description"].Should().Be("Shared library");
        libraryEntry.Facts["projectUrl"].Should().Be("https://modrinth.com/project/library");
        libraryEntry.Facts["editable"].Should().Be("false");
    }

    [Fact]
    public async Task ProfileReportsDisabledRequiredConflictsWithoutInventingMissingMetadata()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var root = Artifact(
            "root",
            "2.0.0",
            dependencies: [new ModDependency("modrinth", "library", ModRelation.Required)]);
        var library = Artifact("library", "1.2.0");
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 2,
                Requested =
                [
                    new RequestedModRoot("modrinth", "root"),
                    new RequestedModRoot("modrinth", "library", Enabled: false),
                    new RequestedModRoot("modrinth", "pending"),
                    new RequestedModRoot("modrinth", "disabled-unknown", Enabled: false),
                ],
                Active = Lock(2, root, library),
            });

        var profile = await ProfileAsync(await ContentAsync(fixture), instanceId);

        var rootEntry = profile.Entries.Single(entry => entry.Id == "modrinth:root");
        rootEntry.Enabled.Should().BeTrue();
        rootEntry.Dependencies.Should().Equal("modrinth:library");
        var libraryEntry = profile.Entries.Single(entry => entry.Id == "modrinth:library");
        libraryEntry.Enabled.Should().BeFalse();
        libraryEntry.Version.Should().Be("1.2.0");
        libraryEntry.Badge.Should().BeNull();
        libraryEntry.Facts["editable"].Should().Be("true");

        var pending = profile.Entries.Single(entry => entry.Id == "modrinth:pending");
        pending.Version.Should().BeNull();
        pending.Dependencies.Should().BeEmpty();
        pending.Facts["editable"].Should().Be("true");
        var unknown = profile.Entries.Single(entry => entry.Id == "modrinth:disabled-unknown");
        unknown.Enabled.Should().BeFalse();
        unknown.Version.Should().BeNull();
        unknown.Dependencies.Should().BeEmpty();

        var conflict = profile.Conflicts.Should().ContainSingle().Subject;
        conflict.PackageId.Should().Be("modrinth:root");
        conflict.Kind.Should().Be(ContentSortConflictKinds.Missing);
        conflict.Message.Should().Contain("modrinth:library").And.Contain("disabled");
        profile.ConflictsFor("modrinth:root").Should().ContainSingle();
        profile.ConflictsFor("modrinth:pending").Should().BeEmpty();
        profile.ConflictsFor("modrinth:disabled-unknown").Should().BeEmpty();
    }

    [Fact]
    public async Task ProfileDoesNotInventConflictWhenClosureMetadataIsIncomplete()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var incomplete = Artifact(
            "incomplete",
            dependencies: [new ModDependency("modrinth", "missing", ModRelation.Required)],
            closureKnown: false);
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "incomplete")],
                Active = Lock(1, incomplete),
            });

        var profile = await ProfileAsync(await ContentAsync(fixture), instanceId);

        var entry = profile.Entries.Should().ContainSingle().Subject;
        entry.Id.Should().Be("modrinth:incomplete");
        entry.Dependencies.Should().BeEmpty();
        profile.Conflicts.Should().BeEmpty();
    }

    [Fact]
    public async Task BulkToggleRefusesNoneditableDependenciesAndCannotFakeDisableRequiredRoot()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var entity = new EntityRef(MinecraftModDesiredState.ComponentId, instanceId);
        var root = Artifact(
            "root",
            "2.0.0",
            dependencies: [new ModDependency("modrinth", "library", ModRelation.Required)]);
        var library = Artifact("library", "1.2.0");
        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 1,
                Requested = [new RequestedModRoot("modrinth", "root")],
                Active = Lock(1, root, library),
            });
        var edit = fixture.Host.Games.Single()
            .Should().BeAssignableTo<IContentEdit>().Subject;

        var dependencyOnly = () => edit.SetEnabledAsync(new ContentToggleRequest(
            instanceId, ["modrinth:library"], Enabled: false, Confirmed: true));
        (await FluentActions.Awaiting(dependencyOnly)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);

        var mixed = () => edit.SetEnabledAsync(new ContentToggleRequest(
            instanceId,
            ["modrinth:root", "modrinth:library"],
            Enabled: false,
            Confirmed: true));
        (await FluentActions.Awaiting(mixed)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
        var untouched = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(entity);
        untouched!.Requested.Single().Enabled.Should().BeTrue();
        untouched.Pending.Should().BeNull();

        await SeedAsync(
            fixture,
            instanceId,
            new MinecraftModDesiredState
            {
                Revision = 10,
                Requested =
                [
                    new RequestedModRoot("modrinth", "root"),
                    new RequestedModRoot("modrinth", "library"),
                ],
                Active = Lock(10, root, library),
            });
        var disableRequired = () => edit.SetEnabledAsync(new ContentToggleRequest(
            instanceId, ["modrinth:library"], Enabled: false, Confirmed: true));
        (await FluentActions.Awaiting(disableRequired)
                .Should().ThrowAsync<ContentCapabilityException>())
            .Which.Code.Should().Be(ContentErrorCodes.Unresolvable);
        var unchanged = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(entity);
        unchanged!.Requested.Should().OnlyContain(request => request.Enabled);
        unchanged.Pending.Should().BeNull();
        unchanged.Active!.Revision.Should().Be(10);

        var together = await edit.SetEnabledAsync(new ContentToggleRequest(
            instanceId,
            ["modrinth:library", "modrinth:root"],
            Enabled: false,
            Confirmed: true));
        together.Entries.Single(entry => entry.Id == "modrinth:root")
            .Enabled.Should().BeFalse();
        together.Entries.Single(entry => entry.Id == "modrinth:library")
            .Enabled.Should().BeFalse();
        together.Conflicts.Should().BeEmpty();
        var disabled = await fixture.Host.ModuleStore.GetAsync<MinecraftModDesiredState>(entity);
        disabled!.Requested.Should().OnlyContain(request => !request.Enabled);
        disabled.Pending.Should().BeNull();
    }

    private static async Task SeedAsync(
        MinecraftModuleFixture fixture,
        string instanceId,
        MinecraftModDesiredState state) =>
        await fixture.Host.ModuleStore.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
            state);

    private static ResolvedModLock Lock(long revision, params ModArtifact[] artifacts) =>
        new(
            revision,
            artifacts.Select(artifact => new ModPin(artifact)).ToArray(),
            new ModGenerationRecipe("g" + revision, []));

    private static ModArtifact Artifact(
        string projectId,
        string version = "1.0.0",
        string? fileName = null,
        IReadOnlyList<ModDependency>? dependencies = null,
        bool closureKnown = true,
        string? title = null,
        string? displayName = null,
        string? author = null,
        long? downloads = null,
        string? description = null,
        string? projectUrl = null) => new(
        "modrinth",
        projectId,
        projectId + "-file",
        version,
        new Uri($"https://example.invalid/{projectId}.jar"),
        new Uri($"https://example.invalid/project/{projectId}"),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha256"] = new string('a', 64),
        },
        ExactSize: 123,
        FileName: fileName ?? projectId + ".jar",
        Compatibility: new ModCompatibility(["1.20.1"], ["fabric"]),
        Dependencies: dependencies ?? [],
        Rank: 0,
        DependencyClosureKnown: closureKnown)
    {
        Title = title,
        DisplayName = displayName,
        Author = author,
        Downloads = downloads,
        Description = description,
        ProjectUrl = projectUrl is null ? null : new Uri(projectUrl),
    };

    private static async Task<IContentGame> ContentAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentGame>().Subject;
    }

    private static async Task<ContentProfile> ProfileAsync(IContentGame content, string instanceId) =>
        (await content.ListProfilesAsync())
        .Single(profile => profile.InstanceId == instanceId);
}
