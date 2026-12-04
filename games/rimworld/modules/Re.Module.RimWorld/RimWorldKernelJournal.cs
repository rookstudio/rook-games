using Re.Eco.RimWorld;
using Re.Kernel.Contracts;
using Re.Kernel;
using Re.Vocab.Core;

namespace Re.Module.RimWorld;

/// <summary>Applies RimWorld's planned file steps through the kernel journal. One session carries
/// the declared roots, recovers anything a previous run left unfinished, refuses the whole plan
/// before the first byte when any step is outside its declaration, and only then lets the
/// reconciler write. A native launch is not applied here: the shared launch workflow owns that
/// process boundary. The platform, not the ecosystem, owns the journal, the staging area and the
/// capabilities.</summary>
internal sealed class RimWorldKernelJournal(
    RimWorldStorage storage,
    KernelWorkspace workspace) : IRimWorldJournal
{
    /// <inheritdoc />
    public void Apply(IReadOnlyList<PlannedStep> steps) =>
        RunVoid(() => ApplyCoreAsync(steps));

    private async Task ApplyCoreAsync(IReadOnlyList<PlannedStep> steps)
    {
        if (steps.Count == 0)
            return;

        var declaration = storage.Describe();
        var roots = steps
            .Select(item => item.Step.Root)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        await using var session = Open(declaration, roots);
        await RecoverAsync(session);

        // A refusal must leave the world untouched, and the reconciler checks each step as it
        // reaches it. Checking every step up front is what turns a mixed plan into one refusal
        // instead of a half-applied list.
        foreach (var planned in steps)
            if (session.Validate(planned.Step) is { } refusal)
                throw Refused(planned.Step, refusal);

        var proposal = KernelSession.Propose(
            Operation("apply"),
            steps.Select(item => item.Step).ToArray());
        foreach (var stage in proposal.Stages)
            proposal.Approve(stage.Id);

        var expected = steps.ToDictionary(
            item => item.Step.Id, item => item.Expected);
        var outcome = await session.Reconciler.ApplyAsync(
            proposal.Operation,
            proposal.ApprovedSteps,
            expected,
            CancellationToken.None).ConfigureAwait(false);
        if (outcome.Kind != OutcomeKind.Complete || outcome.Failed.Count > 0)
        {
            var failed = string.Join(
                "; ",
                outcome.Failed.Select(item => $"{item.Step.Value}: {item.Reason.Code}"));
            throw new InvalidOperationException(
                $"RimWorld could not apply {steps.Count} planned step(s): {outcome.Kind}"
                + (failed.Length == 0 ? string.Empty : $" ({failed})"));
        }
    }

    private KernelSession Open(
        StorageBoundaryDeclaration declaration,
        IReadOnlyList<string> roots) =>
        new(
            workspace,
            grantedAreas: [],
            Seals(declaration),
            grantedSources: null,
            fetcher: null,
            grantedProcesses: null,
            secrets: null,
            grantedStore: null,
            realmRoots: roots
                .Select(root => new KernelRealmRoot(root, root))
                .ToArray());

    private static IReadOnlyList<Seal> Seals(StorageBoundaryDeclaration declaration) =>
        declaration.SealedSubtrees
            .Where(seal => string.Equals(seal.Kind, "fs", StringComparison.Ordinal))
            .Select(seal => new Seal(seal.Kind, seal.Prefix, seal.Reason))
            .ToArray();

    private static async Task RecoverAsync(KernelSession session)
    {
        var recovered = await session.RecoverAsync(CancellationToken.None)
            .ConfigureAwait(false);
        if (recovered.Quarantined.Count > 0)
        {
            throw new InvalidOperationException(
                "RimWorld cannot continue until a human decides what to do with "
                + $"{recovered.Quarantined.Count} quarantined step(s) from an earlier run.");
        }
    }

    private static InvalidOperationException Refused(StepEnvelope step, Diagnostic refusal) =>
        new($"'{step.Id.Value}' was refused before anything was written: "
            + $"{refusal.Code}: {refusal.JournalRef}");

    private static OperationId Operation(string verb) =>
        new($"rimworld:{verb}:{Guid.NewGuid():N}");

    /// <summary>The journal is a synchronous seam for commands that already run synchronously; the
    /// kernel is not, so the work runs on a thread-pool thread and is awaited without a captured
    /// context.</summary>
    private static void RunVoid(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();
}
