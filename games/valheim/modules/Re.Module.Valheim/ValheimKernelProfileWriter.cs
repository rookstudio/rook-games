using Re.Application.Reconciliation;
using Re.Eco.Valheim;
using Re.Kernel;
using Re.Kernel.Contracts;

namespace Re.Module.Valheim;

/// <summary>Applies a resolved Valheim profile change through the kernel. When the host exposes a
/// reconciliation workflow, the ecosystem's own planner is prepared with the change and the
/// workflow journals, grants and applies it; otherwise the same steps are applied through a kernel
/// session directly. Both routes write only relative targets under the declared launcher root, and
/// both refuse an unsafe or escaping path before any file is touched.</summary>
internal sealed class ValheimKernelProfileWriter : IValheimProfileWriter
{
    private readonly ValheimLayout _layout;
    private readonly KernelWorkspace _workspace;
    private readonly ValheimPlan? _plan;
    private readonly ReconciliationWorkflow? _reconciliation;

    public ValheimKernelProfileWriter(
        ValheimLayout layout,
        KernelWorkspace workspace,
        ValheimPlan? plan = null,
        ReconciliationWorkflow? reconciliation = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        if (reconciliation is not null && plan is null)
        {
            throw new ArgumentException(
                "A reconciliation workflow needs the ecosystem planner to prepare.",
                nameof(plan));
        }
        _plan = plan;
        _reconciliation = reconciliation;
    }

    public async Task ApplyAsync(ValheimProfileChange change, CancellationToken ct)
    {
        // Build first: an unsafe target is refused before either route records an intent.
        var steps = ValheimSteps.Build(_layout, change);
        if (steps.Count == 0)
            return;

        if (_reconciliation is { } workflow)
        {
            _plan!.Prepare(change);
            try
            {
                var operation = new OperationId($"valheim:profile:{change.ProfileName}");
                var irreversible = new Proposal(
                        operation,
                        steps.Select(step => step.Step).ToArray())
                    .Stages
                    .Where(stage => stage.Irreversible)
                    .Select(stage => stage.Id)
                    .ToArray();
                var result = await workflow.InstallAsync(
                    new ReconciliationApplyRequest(
                        new ReconciliationTarget(
                            change.ProfileName, ValheimPlugin.Kind),
                        ReconciliationSourceConsent.None,
                        irreversible),
                    ct).ConfigureAwait(false);
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"The kernel did not settle the profile change for '{change.ProfileName}': "
                        + $"{result.Code} ({result.Outcome}; applied {result.Applied}, skipped "
                        + $"{result.Skipped}, declined {result.DeclinedStages.Count}, recovered "
                        + $"{result.Recovered.Count}"
                        + (result.Failed.Count == 0
                            ? string.Empty
                            : "; failed " + string.Join(", ", result.Failed.Select(failure =>
                                $"{failure.Step.Value}: {failure.Code}")))
                        + ").");
                }
            }
            finally
            {
                _plan!.Clear(change.ProfileName);
            }
            return;
        }

        var expected = steps.ToDictionary(step => step.Step.Id, step => step.Expected);
        var root = ValheimSteps.RootOf(_layout);
        await using var session = new KernelSession(
            _workspace,
            [],
            realmRoots:
            [
                KernelRealmRoot.World(_workspace),
                new KernelRealmRoot(root, root),
            ]);
        var proposal = KernelSession.Propose(
            new OperationId($"valheim:profile:{change.ProfileName}"),
            steps.Select(step => step.Step).ToArray());
        foreach (var stage in proposal.Stages)
            proposal.Approve(stage.Id);
        var outcome = await session.Reconciler.ApplyAsync(
            proposal.Operation,
            proposal.ApprovedSteps,
            expected,
            ct).ConfigureAwait(false);
        if (outcome.Kind != OutcomeKind.Complete || outcome.Failed.Count > 0)
        {
            throw new InvalidOperationException(
                "The kernel did not settle the profile change for "
                + $"'{change.ProfileName}': {outcome.Kind}"
                + (outcome.Failed.Count == 0
                    ? string.Empty
                    : " (" + string.Join(", ", outcome.Failed.Select(failure =>
                        $"{failure.Step.Value}: {failure.Reason.Code}")) + ")")
                + ".");
        }
    }
}
