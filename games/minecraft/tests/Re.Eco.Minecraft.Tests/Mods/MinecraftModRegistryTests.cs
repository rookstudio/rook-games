using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Testing;

namespace Re.Eco.Minecraft.Tests.Mods;

public sealed class MinecraftModRegistryTests
{
    private const string Minecraft = "1.20.1";
    private const string Fabric = "fabric";

    [Fact]
    public async Task ChangesPersistPendingRevisionWithoutReplacingActiveGeneration()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("root"));

        var first = await registry.AddAsync("main", "modrinth", "root");
        var active = await registry.ConfirmAppliedAsync(
            "main", first.Lock.Revision, first.Recipe.Generation);
        var second = await registry.DisableAsync("main", "modrinth", "root");

        second.State.Active.Should().Be(active.Active);
        second.State.Pending.Should().Be(second.Lock);
        second.State.Revision.Should().Be(2);
        second.Lock.Mods.Should().BeEmpty();
        (await new MinecraftModRegistry(store, instances,
            [new FakeProvider(Artifact("root"))]).GetAsync("main")).Should().Be(second.State);
    }

    [Fact]
    public async Task FailureAndCancellationLeavePersistedStateUntouched()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("root"));
        var pending = await registry.AddAsync("main", "modrinth", "root");
        var before = await registry.GetAsync("main");

        var failure = async () => await registry.AddAsync("main", "modrinth", "missing");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancellation = async () => await registry.DisableAsync(
            "main", "modrinth", "root", cancelled.Token);

        await failure.Should().ThrowAsync<ModResolutionException>();
        await cancellation.Should().ThrowAsync<OperationCanceledException>();
        (await registry.GetAsync("main")).Should().Be(before);
        before.Pending.Should().Be(pending.Lock);
    }

    [Fact]
    public async Task ConfirmationMustMatchTheCurrentPendingRevisionAndGeneration()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("root"));
        var pending = await registry.AddAsync("main", "modrinth", "root");

        var wrongRevision = async () => await registry.ConfirmAppliedAsync(
            "main", pending.Lock.Revision + 1, pending.Recipe.Generation);
        var wrongGeneration = async () => await registry.ConfirmAppliedAsync(
            "main", pending.Lock.Revision, new string('0', 64));

        await wrongRevision.Should().ThrowAsync<ModActivationException>();
        await wrongGeneration.Should().ThrowAsync<ModActivationException>();
        (await registry.GetAsync("main")).Pending.Should().Be(pending.Lock);
    }

    [Fact]
    public async Task EqualInstancesShareGenerationIdentityButNotActiveDescriptors()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "one", "One", Minecraft, MinecraftLoader.Fabric("0.16")));
        await instances.CreateAsync(new CreateMinecraftInstance(
            "two", "Two", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("root"));

        var one = await registry.AddAsync("one", "modrinth", "root");
        var two = await registry.AddAsync("two", "modrinth", "root");
        await registry.ConfirmAppliedAsync("one", one.Lock.Revision, one.Recipe.Generation);

        one.Recipe.Generation.Should().Be(two.Recipe.Generation);
        (await registry.GetAsync("one")).Active.Should().NotBeNull();
        (await registry.GetAsync("two")).Active.Should().BeNull();
    }

    [Fact]
    public async Task UnprovenDependencyClosureIsATypedAuthorityRefusalAndIsNotPersisted()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("root", closureKnown: false));

        var add = async () => await registry.AddAsync("main", "modrinth", "root");

        await add.Should().ThrowAsync<ModAuthorityException>().WithMessage("*dependency closure*");
        (await registry.GetAsync("main")).Revision.Should().Be(0);
    }

    [Fact]
    public async Task MergeAddsToExistingRootsSharingDependenciesAndPreservingDisabledAndPins()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(
            store,
            instances,
            Artifact("pinned", version: "1", fileId: "pinned-old", rank: 1),
            Artifact("pinned", version: "2", fileId: "pinned-new", rank: 2),
            Artifact("off", version: "1", fileId: "off-1", rank: 1),
            Artifact("lib", version: "1", fileId: "lib-1", rank: 1),
            Artifact(
                "first",
                version: "1",
                fileId: "first-1",
                rank: 1,
                dependencies: [new ModDependency("modrinth", "lib", ModRelation.Required)]),
            Artifact(
                "second",
                version: "1",
                fileId: "second-1",
                rank: 1,
                dependencies: [new ModDependency("modrinth", "lib", ModRelation.Required)]));
        await registry.AddAsync("main", "modrinth", "pinned", pinnedVersion: "pinned-old");
        await registry.AddAsync("main", "modrinth", "off");
        await registry.DisableAsync("main", "modrinth", "off");
        var before = await registry.GetAsync("main");
        var selections = new[]
        {
            new RequestedModRoot("modrinth", "first"),
            new RequestedModRoot("modrinth", "second"),
            // A repeated selection is collapsed rather than refused as a duplicate.
            new RequestedModRoot("modrinth", "first"),
        };

        var planned = await registry.PlanAsync("main", selections);
        var merged = await registry.MergeAsync("main", selections);

        planned.Recipe.Generation.Should().Be(merged.Recipe.Generation);
        merged.State.Revision.Should().Be(before.Revision + 1);
        merged.State.Requested.Select(root =>
                (root.ProjectId, root.Enabled, root.PinnedFileId))
            .Should().Equal(
                ("first", true, (string?)null),
                ("off", false, (string?)null),
                ("pinned", true, (string?)"pinned-old"),
                ("second", true, (string?)null));
        merged.Lock.Mods.Select(pin => pin.Artifact.ProjectId).Should()
            .Equal("first", "lib", "pinned", "second");
        merged.Lock.Mods.Single(pin => pin.Artifact.ProjectId == "lib")
            .Artifact.FileId.Should().Be("lib-1");
        merged.Lock.Mods.Single(pin => pin.Artifact.ProjectId == "pinned")
            .Artifact.FileId.Should().Be("pinned-old");
        merged.Lock.Mods.Should().NotContain(pin => pin.Artifact.ProjectId == "off");

        var again = await registry.MergeAsync(
            "main", [new RequestedModRoot("modrinth", "pinned")]);
        again.State.Requested.Single(root => root.ProjectId == "pinned")
            .PinnedFileId.Should().Be("pinned-old");
        var addDuplicate = async () => await registry.AddAsync("main", "modrinth", "pinned");
        await addDuplicate.Should().ThrowAsync<ModResolutionException>()
            .WithMessage("*already requested*");
    }

    [Fact]
    public async Task MergeRefusalDoesNotPersistTheRootsThatResolvedBeforeTheFailure()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = Registry(store, instances, Artifact("first"));
        await registry.AddAsync("main", "modrinth", "first");
        var before = await registry.GetAsync("main");

        var merge = async () => await registry.MergeAsync(
            "main",
            [
                new RequestedModRoot("modrinth", "first"),
                new RequestedModRoot("modrinth", "missing"),
            ]);

        await merge.Should().ThrowAsync<ModResolutionException>();
        (await registry.GetAsync("main")).Should().Be(before);
        before.Requested.Should().ContainSingle().Which.ProjectId.Should().Be("first");
    }

    private static MinecraftModRegistry Registry(
        InMemoryStore store,
        MinecraftInstanceRegistry instances,
        params ModArtifact[] artifacts) =>
        new(store, instances, [new FakeProvider(artifacts)]);

    private static ModArtifact Artifact(
        string projectId,
        bool closureKnown = true,
        string version = "1",
        string? fileId = null,
        long rank = 1,
        IReadOnlyList<ModDependency>? dependencies = null) => new(
        "modrinth",
        projectId,
        fileId ?? projectId + "-file",
        version,
        new Uri($"https://cdn.modrinth.com/{projectId}.jar"),
        new Uri($"https://modrinth.com/mod/{projectId}/version/{version}"),
        new Dictionary<string, string> { ["sha512"] = new('a', 128) },
        12,
        projectId + ".jar",
        new([Minecraft], [Fabric]),
        dependencies ?? [],
        rank,
        closureKnown);

    private sealed class FakeProvider(params ModArtifact[] artifacts) : IModMetadataProvider
    {
        public string Provider => "modrinth";

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query,
            string minecraftVersion,
            string loader,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModSearchHit>>([]);

        public Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
            string projectId,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<ModArtifact>>(
                artifacts.Where(artifact => artifact.ProjectId == projectId).ToArray());
        }
    }
}
