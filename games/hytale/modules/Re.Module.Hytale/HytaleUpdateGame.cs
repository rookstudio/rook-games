using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's content-update capability: the named or selected instance's catalog-managed
/// mods. The check is a read-only plan against the same resolver an install uses, so the platform's
/// update row names the exact file each mod would move to. Apply downloads those files and writes
/// the content lock; local entries, disabled entries and game files are never touched.</summary>
internal sealed class HytaleUpdateGame(HytaleModsService mods) : IGameUpdate
{
    public string GameId => HytaleGameStatus.EcosystemId;

    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var plan = await PlanAsync(instanceId, ct).ConfigureAwait(false);
        var changes = Describe(plan);
        var available = plan.Changes.Count > 0;
        return new GameUpdateCheck(
            GameId,
            plan.InstanceId,
            null,
            null,
            available,
            available
                ? $"{plan.Changes.Count} catalog mod(s) have a newer compatible file."
                : plan.Warnings.Count == 0
                    ? "Catalog-managed mods are current."
                    : "No catalog mod can move; see the listed reasons.",
            changes);
    }

    public async Task<GameUpdateResult> ApplyAsync(
        GameUpdateApplyRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!string.Equals(request.GameId, GameId, StringComparison.Ordinal))
        {
            throw new UpdateException(
                UpdateErrorCodes.ApplyFailed,
                $"Hytale cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new UpdateException(
                UpdateErrorCodes.ConfirmationRequired,
                "Updating catalog mods downloads files. Re-run with --yes to confirm.");
        }

        var plan = await PlanAsync(request.InstanceId, ct).ConfigureAwait(false);
        if (plan.Changes.Count == 0)
        {
            return new GameUpdateResult(
                GameId, plan.InstanceId, false, null, null, 0,
                "Catalog-managed mods are current.", Describe(plan));
        }

        progress?.Report(new GameUpdateProgress("download catalog mods"));
        HytaleModsResult result;
        try
        {
            result = await mods.UpdateAsync(request.InstanceId, allowDownload: true, ct)
                .ConfigureAwait(false);
        }
        catch (HytaleException exception)
        {
            throw new UpdateException(UpdateErrorCodes.ApplyFailed, exception.Message);
        }

        progress?.Report(new GameUpdateProgress("write content lock", 1));
        var changes = Describe(plan).Concat(result.Warnings).ToArray();
        return new GameUpdateResult(
            GameId,
            plan.InstanceId,
            result.Changes.Count > 0,
            null,
            null,
            result.Changes.Count,
            $"{result.Changes.Count} catalog mod(s) updated in '{plan.InstanceName}'.",
            changes);
    }

    private async Task<HytaleModUpdatePlan> PlanAsync(string? instanceId, CancellationToken ct)
    {
        try
        {
            return await mods.PlanUpdateAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (HytaleException exception)
        {
            throw new UpdateException(UpdateErrorCodes.CheckFailed, exception.Message);
        }
    }

    private static IReadOnlyList<string> Describe(HytaleModUpdatePlan plan) =>
        plan.Changes
            .Select(change => $"{change.Name}: {change.FromFileId} -> {change.ToFileId}")
            .Concat(plan.Warnings)
            .ToArray();
}
