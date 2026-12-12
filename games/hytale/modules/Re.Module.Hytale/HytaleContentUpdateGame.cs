using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's content-update capability: the named or selected instance's catalog-managed
/// mods. The check is a read-only plan against the same resolver an install uses, so the platform's
/// update row names the exact file each mod would move to. Apply downloads those files and writes
/// the content lock; local entries, disabled entries and game files are never touched.</summary>
internal sealed class HytaleContentUpdateGame(HytaleModsService mods) : IContentUpdate
{
    public string GameId => HytaleGameStatus.EcosystemId;

    public async Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var plan = await PlanAsync(instanceId, ct).ConfigureAwait(false);
        var changes = Describe(plan);
        var available = plan.Changes.Count > 0;
        return new ContentUpdateCheck(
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

    public async Task<ContentUpdateResult> ApplyAsync(
        ContentUpdateApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!string.Equals(request.GameId, GameId, StringComparison.Ordinal))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ApplyFailed,
                $"Hytale cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Updating catalog mods downloads files. Re-run with --yes to confirm.");
        }

        var plan = await PlanAsync(request.InstanceId, ct).ConfigureAwait(false);
        if (plan.Changes.Count == 0)
        {
            return new ContentUpdateResult(
                GameId, plan.InstanceId, false, null, null, 0,
                "Catalog-managed mods are current.", Describe(plan));
        }

        progress?.Report(new ContentUpdateProgress("download catalog mods"));
        HytaleModsResult result;
        try
        {
            result = await mods.UpdateAsync(
                request.InstanceId,
                allowDownload: true,
                progress is null ? null : new UpdateProgress(progress),
                ct).ConfigureAwait(false);
        }
        catch (HytaleException exception)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        progress?.Report(new ContentUpdateProgress("write content lock", 1));
        var changes = Describe(plan).Concat(result.Warnings).ToArray();
        return new ContentUpdateResult(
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
            throw new ContentUpdateException(ContentUpdateErrorCodes.CheckFailed, exception.Message);
        }
    }

    private static IReadOnlyList<string> Describe(HytaleModUpdatePlan plan) =>
        plan.Changes
            .Select(change => $"{change.Name}: {change.FromFileId} -> {change.ToFileId}")
            .Concat(plan.Warnings)
            .ToArray();

    private sealed class UpdateProgress(IProgress<ContentUpdateProgress> sink)
        : IProgress<HytaleModProgress>
    {
        public void Report(HytaleModProgress value)
        {
            var fraction = value.TotalBytes > 0
                ? Math.Clamp((double)value.CompletedBytes / value.TotalBytes, 0, 1)
                : value.Total > 0
                    ? Math.Clamp((double)value.Completed / value.Total, 0, 1)
                    : 0;
            sink.Report(new ContentUpdateProgress(
                value.Stage, fraction, value.Completed, value.Total));
        }
    }
}
