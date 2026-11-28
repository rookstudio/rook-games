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

    private static MinecraftModRegistry Registry(
        InMemoryStore store,
        MinecraftInstanceRegistry instances,
        params ModArtifact[] artifacts) =>
        new(store, instances, [new FakeProvider(artifacts)]);

    private static ModArtifact Artifact(string projectId, bool closureKnown = true) => new(
        "modrinth",
        projectId,
        projectId + "-file",
        "1",
        new Uri($"https://cdn.modrinth.com/{projectId}.jar"),
        new Uri($"https://modrinth.com/mod/{projectId}/version/1"),
        new Dictionary<string, string> { ["sha512"] = new('a', 128) },
        12,
        projectId + ".jar",
        new([Minecraft], [Fabric]),
        [],
        1,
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
