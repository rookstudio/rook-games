using FluentAssertions;
using Re.Abi;
using Re.Application;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Module.Minecraft.Tests;

/// <summary>The platform content apply shares the single moderation workflow: every selected root
/// merges into the existing requested set in one revision, reconciles once, and confirms the exact
/// planned generation; a resolution refusal writes nothing.</summary>
public sealed class MinecraftModSelectionApplyTests
{
    private const string Minecraft = "1.20.1";
    private const string Fabric = "fabric";

    [Fact]
    public async Task ApplySelectionsAddsToExistingRootsAndConfirmsOnePlannedGeneration()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = new MinecraftModRegistry(store, instances,
        [
            new FakeProvider(
                Artifact("pinned", version: "1", fileId: "pinned-old", rank: 1),
                Artifact("pinned", version: "2", fileId: "pinned-new", rank: 2),
                Artifact("off", version: "1", fileId: "off-1"),
                Artifact("lib", version: "1", fileId: "lib-1"),
                Artifact("first", version: "1", fileId: "first-1",
                    dependencies: [new ModDependency("modrinth", "lib", ModRelation.Required)]),
                Artifact("second", version: "1", fileId: "second-1",
                    dependencies: [new ModDependency("modrinth", "lib", ModRelation.Required)])),
        ]);
        await registry.AddAsync("main", "modrinth", "pinned", pinnedVersion: "pinned-old");
        await registry.AddAsync("main", "modrinth", "off");
        await registry.DisableAsync("main", "modrinth", "off");
        var workflow = new RecordingWorkflow();
        var adapter = new ModOperationsAdapter(
            new InstanceModSearchService(new MinecraftInstanceResolver(instances), []),
            instances,
            registry,
            workflow);
        RequestedModRoot[] roots =
        [
            new("modrinth", "first"),
            new("modrinth", "second"),
        ];

        var planned = await registry.PlanAsync("main", roots);
        var result = await adapter.ApplySelectionsAsync(
            "main", roots, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        workflow.Installs.Should().Be(1);
        var state = await registry.GetAsync("main");
        state.Pending.Should().BeNull();
        state.Active.Should().NotBeNull();
        state.Active!.Revision.Should().Be(planned.Lock.Revision);
        state.Active.Recipe.Generation.Should().Be(planned.Recipe.Generation);
        state.Active.Mods.Select(pin => pin.Artifact.ProjectId).Should()
            .Equal("first", "lib", "pinned", "second");
        state.Active.Mods.Single(pin => pin.Artifact.ProjectId == "pinned")
            .Artifact.FileId.Should().Be("pinned-old");
        state.Requested.Select(root =>
                (root.ProjectId, root.Enabled, root.PinnedFileId))
            .Should().Equal(
                ("first", true, (string?)null),
                ("off", false, (string?)null),
                ("pinned", true, (string?)"pinned-old"),
                ("second", true, (string?)null));
    }

    [Fact]
    public async Task ApplySelectionsRefusalDoesNotPersistEarlierRoots()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", Minecraft, MinecraftLoader.Fabric("0.16")));
        var registry = new MinecraftModRegistry(store, instances,
            [new FakeProvider(Artifact("first"))]);
        await registry.AddAsync("main", "modrinth", "first");
        var before = await registry.GetAsync("main");
        var workflow = new RecordingWorkflow();
        var adapter = new ModOperationsAdapter(
            new InstanceModSearchService(new MinecraftInstanceResolver(instances), []),
            instances,
            registry,
            workflow);

        var apply = () => adapter.ApplySelectionsAsync(
            "main",
            [
                new RequestedModRoot("modrinth", "first"),
                new RequestedModRoot("modrinth", "missing"),
            ],
            CancellationToken.None);

        await apply.Should().ThrowAsync<ModResolutionException>();
        workflow.Installs.Should().Be(0);
        (await registry.GetAsync("main")).Should().Be(before);
    }

    private static ModArtifact Artifact(
        string projectId,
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
        DependencyClosureKnown: true);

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

    private sealed class RecordingWorkflow : IReconciliationWorkflow
    {
        public int Installs { get; private set; }

        public Task<ReconciliationPlan> PlanAsync(
            ReconciliationTarget target,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ReconciliationApplyResult> InstallAsync(
            ReconciliationApplyRequest request,
            CancellationToken ct = default,
            IProgress<ReconcileProgress>? progress = null)
        {
            Installs++;
            return Task.FromResult(new ReconciliationApplyResult(
                MinecraftPlugin.Id,
                new EntityRef(
                    request.Target.Kind ?? MinecraftPlugin.Kind,
                    request.Target.Subject),
                OperationStatus.Succeeded,
                "ok",
                OutcomeKind.Complete,
                Applied: 1,
                Skipped: 0,
                Failed: [],
                DeclinedStages: [],
                Recovered: [],
                UnconsentedSources: []));
        }

        public Task<ReconciliationApplyResult> RepairAsync(
            ReconciliationApplyRequest request,
            CancellationToken ct = default,
            IProgress<ReconcileProgress>? progress = null) =>
            throw new NotSupportedException();

        public Task<ReconciliationApplyResult> StageOverridesAsync(
            ReconciliationTarget target,
            string archivePath,
            IReadOnlyList<PlannedStep> steps,
            CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<ReconciliationInspection> InspectAsync(
            ReconciliationTarget target,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
