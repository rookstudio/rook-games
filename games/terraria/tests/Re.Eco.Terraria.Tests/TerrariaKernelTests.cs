using FluentAssertions;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Terraria;
using Re.Host;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Terraria.Tests;

/// <summary>The Terraria profile is planned and applied like any other subject: the declared data
/// root is the realm, effects are relative to it, the enabled file is replaced in place, an absent
/// staging file is a successful delete, and the user's worlds stay sealed.</summary>
public sealed class TerrariaKernelTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-kernel", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private TerrariaLayout Layout() =>
        TerrariaLayout.FromDataRoot(Path.Combine(_root, "save"));

    private static EntityRef Subject() =>
        new(TerrariaPlugin.Kind, TerrariaPlugin.SubjectId);

    [Fact]
    public async Task TheBoundaryDeclaresTheDataRootAndSealsUserSaves()
    {
        var layout = Layout();
        var declaration = await new TerrariaStorageBoundaryProvider(layout)
            .DescribeAsync(Subject(), default);

        declaration.WritableRoots.Should().ContainSingle()
            .Which.Target.Should().Be(layout.DataRoot);
        declaration.WritableRoots[0].Custody.Should().Be(Custody.Owned);
        declaration.SealedSubtrees.Select(seal => seal.Prefix)
            .Should().BeEquivalentTo(["Worlds", "Players"]);

        var wrong = () => new TerrariaStorageBoundaryProvider(layout)
            .DescribeAsync(new EntityRef("eco:other/profile", "x"), default);
        await wrong.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task ThePlanWritesEnabledJsonRelativeToTheDataRoot()
    {
        var layout = Layout();
        var state = new TerrariaModSetStore(new InMemoryStore());
        await state.SetAsync(
            ["CalamityMod", "CalamityModMusic", "calamitymod", "../escape"], default);
        var plan = new TerrariaPlan(layout, state);

        var steps = await plan.PlanAsync(Subject(), default);

        steps.Should().HaveCount(2);
        var write = steps[0];
        write.Step.Root.Should().Be(layout.DataRoot,
            "the declared absolute root is the realm id the step routes to");
        write.Step.Effects.Should().ContainSingle();
        write.Step.Effects[0].Kind.Should().Be(EffectKinds.FileSystem);
        write.Step.Effects[0].Write.Should().BeTrue();
        write.Step.Effects[0].Target.Should().Be("tModLoader/Mods/enabled.json");
        write.Step.Body.Bytes.ToArray().Should().Equal(
            TerrariaEnabledFile.Render(["CalamityMod", "CalamityModMusic"]));
        write.Expected["tModLoader/Mods/enabled.json"].Should().Be(
            Promise.Of(write.Step.Body.Bytes.Span));

        var cleanup = steps[1];
        cleanup.Step.Root.Should().Be(layout.DataRoot);
        cleanup.Step.Effects.Should().ContainSingle();
        cleanup.Step.Effects[0].Kind.Should().Be(EffectKinds.FileDelete);
        cleanup.Step.Effects[0].Write.Should().BeTrue();
        cleanup.Step.Effects[0].Target.Should().Be("tModLoader/Mods/enabled.json.tmp");
    }

    [Fact]
    public async Task ApplyingThePlanReplacesEnabledJsonAndRemovesTheStagingFile()
    {
        var layout = Layout();
        Directory.CreateDirectory(layout.Mods);
        await File.WriteAllTextAsync(layout.EnabledFile + ".tmp", "stale");
        var state = new TerrariaModSetStore(new InMemoryStore());
        await state.SetAsync(["CalamityMod", "CalamityModMusic"], default);
        var plan = new TerrariaPlan(layout, state);
        var steps = await plan.PlanAsync(Subject(), default);

        await using var session = await SessionAsync(layout);
        var outcome = await ApplyAsync(session, steps, "mods");

        outcome.Kind.Should().Be(OutcomeKind.Complete);
        (await File.ReadAllBytesAsync(layout.EnabledFile)).Should().Equal(
            TerrariaEnabledFile.Render(["CalamityMod", "CalamityModMusic"]));
        File.Exists(layout.EnabledFile + ".tmp").Should().BeFalse();

        // Re-planning and re-applying the same desired set is idempotent: the delete's absent
        // target is exactly what it promises.
        var again = await plan.PlanAsync(Subject(), default);
        var second = await ApplyAsync(session, again, "mods-again");
        second.Kind.Should().Be(OutcomeKind.Complete);
        File.Exists(layout.EnabledFile + ".tmp").Should().BeFalse();
    }

    [Fact]
    public async Task APlanIntoTheSealedWorldsIsRefusedBeforeAnyEffect()
    {
        var layout = Layout();
        Directory.CreateDirectory(Path.Combine(layout.DataRoot, "Worlds"));
        var world = Path.Combine(layout.DataRoot, "Worlds", "Main.wld");
        await File.WriteAllTextAsync(world, "world");
        var step = new StepEnvelope(
            new StepId("world-write"),
            [new Effect(EffectKinds.FileSystem, "Worlds/Main.wld", Write: true)],
            Reversibility.Compensable,
            Interruptible: true,
            new Payload("test/write@1", default))
        {
            Root = layout.DataRoot,
        };

        await using var session = await SessionAsync(layout);
        var diagnostic = session.Validate(step);

        diagnostic.Should().NotBeNull();
        diagnostic!.Code.Should().Be("capability.sealed");
        (await File.ReadAllTextAsync(world)).Should().Be("world");
    }

    [Fact]
    public async Task ModCommandsRouteEnabledWritesThroughTheApplySeam()
    {
        var layout = Layout();
        var apply = new RecordingApply();
        var mods = new TerrariaMods(
            layout, null, null, null, isGameRunning: () => false, apply: apply);

        await mods.WriteEnabledAsync(["B", "a", "bad/name", "A"], default);

        apply.Calls.Should().ContainSingle();
        apply.Calls[0].Should().Equal("a", "B");
        File.Exists(layout.EnabledFile).Should().BeFalse(
            "a wired apply owns the write, so the command must not touch the file itself");
    }

    [Fact]
    public async Task TheRegisteredProfileConvergesThroughTheReconciliationWorkflow()
    {
        var layout = Layout();
        Directory.CreateDirectory(layout.Mods);
        await File.WriteAllTextAsync(layout.EnabledFile + ".tmp", "stale");
        var store = new InMemoryStore();
        var host = new PluginHost(
            store, new InMemoryEvents(), new InMemoryJobs(), new InMemorySecretVault());
        host.AddPlugin(
            new PluginId("test.vocabulary"), new VocabularyPlugin(), TrustLevel.Trusted);
        host.AddPlugin(
            TerrariaPlugin.Id, new TerrariaPlugin(layout, store), TrustLevel.Trusted);
        await host.BuildAsync();
        var workspace = new KernelWorkspace(Path.Combine(_root, "kernel"));
        var apply = new Re.Module.Terraria.KernelModFileApply(
            new ReconciliationWorkflow(host, workspace),
            new TerrariaModSetStore(store));

        await apply.WriteEnabledAsync(["CalamityMod", "CalamityModMusic"], default);

        (await File.ReadAllBytesAsync(layout.EnabledFile)).Should().Equal(
            TerrariaEnabledFile.Render(["CalamityMod", "CalamityModMusic"]));
        File.Exists(layout.EnabledFile + ".tmp").Should().BeFalse();
        (await new TerrariaModSetStore(store).TryGetPendingAsync(default)).Should().BeNull(
            "a successful apply clears the pending intent so the next plan reads the file");
    }

    private async Task<KernelSession> SessionAsync(TerrariaLayout layout)
    {
        var declaration = await new TerrariaStorageBoundaryProvider(layout)
            .DescribeAsync(Subject(), default);
        var writable = declaration.WritableRoots
            .Where(root => root.Kind == "fs")
            .Select(root => root.Target)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var seals = declaration.SealedSubtrees
            .Where(seal => seal.Kind == "fs")
            .Select(seal => new Seal(seal.Kind, seal.Prefix, seal.Reason))
            .ToArray();
        var roots = writable
            .Where(Path.IsPathRooted)
            .Select(path => new KernelRealmRoot(path, path))
            .ToArray();
        return new KernelSession(
            new KernelWorkspace(Path.Combine(_root, "kernel")),
            writable,
            seals,
            grantedSources: null,
            fetcher: null,
            grantedProcesses: null,
            secrets: null,
            grantedStore: null,
            realmRoots: roots);
    }

    private static async Task<ApplyOutcome> ApplyAsync(
        KernelSession session,
        IReadOnlyList<PlannedStep> steps,
        string operation)
    {
        var expected = steps.ToDictionary(step => step.Step.Id, step => step.Expected);
        var proposal = KernelSession.Propose(
            new OperationId(operation),
            steps.Select(step => step.Step).ToArray());
        foreach (var stage in proposal.Stages)
            proposal.Approve(stage.Id);
        return await session.Reconciler.ApplyAsync(
            proposal.Operation, proposal.ApprovedSteps, expected, CancellationToken.None);
    }

    private sealed class RecordingApply : ITerrariaModFileApply
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public Task WriteEnabledAsync(IReadOnlyList<string> names, CancellationToken ct)
        {
            Calls.Add(names);
            return Task.CompletedTask;
        }
    }

    /// <summary>The platform points a host needs before a module may contribute to them.</summary>
    private sealed class VocabularyPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder)
        {
            var policy = new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                TrustLevel.Signed,
                WireMode.Serializable);
            builder.DefineExtensionPoint<SubjectKindDeclaration>(
                VocabularyPoints.SubjectKinds, policy);
            builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, policy);
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
