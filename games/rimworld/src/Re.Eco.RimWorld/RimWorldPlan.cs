using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>States a RimWorld install's desired load order as steps the platform may schedule,
/// verify and refuse. The desired state is a stored profile: applying profile <c>P</c> means
/// <c>ModsConfig.xml</c> holds <c>P</c>'s active list, which is the one durable wish RimWorld has
/// and the same plan <c>rl rimworld profiles apply</c> executes. The plan writes no byte itself; it
/// names the root and the relative target of every write and lets the bound journal perform it.</summary>
public sealed class RimWorldPlan(RimWorldWorkspace workspace) : IReconcilable
{
    /// <inheritdoc />
    public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, RimWorldSubject.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a RimWorld install.", nameof(subject));
        ct.ThrowIfCancellationRequested();

        // The subject id names the profile to converge on. Planning reads that profile and the
        // installed catalog, and refuses exactly as the command does when either is unusable.
        return Task.FromResult(workspace.PlanApplyProfile(subject.Id).Steps);
    }
}
