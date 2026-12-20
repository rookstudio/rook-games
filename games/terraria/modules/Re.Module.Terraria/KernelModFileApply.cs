using Re.Application.Reconciliation;
using Re.Eco.Terraria;

namespace Re.Module.Terraria;

/// <summary>Applies the desired enabled-mod set through the kernel: the set is recorded durably,
/// then a reconciliation plan writes tModLoader's <c>enabled.json</c> under the profile's declared
/// data root and removes a stale staging file. A failed or partial apply is reported to the caller
/// instead of pretending the file changed.</summary>
internal sealed class KernelModFileApply(
    IReconciliationWorkflow reconciliation,
    TerrariaModSetStore modSet) : ITerrariaModFileApply
{
    /// <inheritdoc />
    public async Task WriteEnabledAsync(IReadOnlyList<string> names, CancellationToken ct)
    {
        await modSet.SetAsync(names, ct).ConfigureAwait(false);
        var result = await reconciliation.InstallAsync(
            new ReconciliationApplyRequest(
                new ReconciliationTarget(TerrariaPlugin.SubjectId, TerrariaPlugin.Kind),
                ReconciliationSourceConsent.None,
                []),
            ct).ConfigureAwait(false);

        if (result.Succeeded)
        {
            await modSet.ClearAsync(ct).ConfigureAwait(false);
            return;
        }

        var detail = result.Failed.Count == 0
            ? result.Code
            : result.Code + ": " + string.Join(
                ", ",
                result.Failed.Select(failure => $"{failure.Step.Value} ({failure.Code})"));
        throw new InvalidOperationException(
            $"tModLoader's enabled.json was not written ({detail}).");
    }
}
