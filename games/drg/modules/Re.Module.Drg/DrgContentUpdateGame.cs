using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>DRG's content-update capability: the mod.io-backed entries of the active profile. The
/// check compares every recorded file id with the catalogue without downloading content; apply
/// refreshes those entries and then rebuilds <c>mods_P.pak</c>, so a reported update is mounted on
/// the next launch instead of only sitting in the library. Steam still owns the game binary and the
/// module never touches it.</summary>
internal sealed class DrgContentUpdateGame(DrgMods mods) : IContentUpdate
{
    public string GameId => DrgGameStatus.EcosystemId;

    public async Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        DrgModIoUpdateReport? report;
        try
        {
            var listing = await mods.CheckUpdatesAsync(allowNetwork: true, ct).ConfigureAwait(false);
            report = listing.Updates;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.CheckFailed, exception.Message);
        }

        if (report is null || report.Checked == 0)
        {
            return new ContentUpdateCheck(
                GameId, ProfileOf(), null, null, false, "No mod.io mods in the active profile.", []);
        }

        var changes = report.Entries
            .Where(entry => entry.UpdateAvailable)
            .OrderBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(entry => entry.InstalledFileId is null
                ? $"{entry.Name}: pin the published file {entry.LatestFileId}"
                : $"{entry.Name}: file {entry.InstalledFileId} -> {entry.LatestFileId}")
            .Concat(report.Warnings)
            .ToArray();
        return new ContentUpdateCheck(
            GameId,
            ProfileOf(),
            null,
            null,
            report.Updates > 0,
            report.Updates == 0
                ? $"{report.Checked} mod.io mod(s) match the catalogue."
                : $"{report.Updates} of {report.Checked} mod.io mod(s) have a newer file; "
                    + "applying rebuilds mods_P.pak.",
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
                $"DRG cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Refreshing mods downloads content and rewrites mods_P.pak. Re-run with --yes.");
        }

        progress?.Report(new ContentUpdateProgress("check mod.io"));
        var checkedBefore = await CheckAsync(request.InstanceId, ct).ConfigureAwait(false);
        if (!checkedBefore.Available)
        {
            return new ContentUpdateResult(
                GameId, checkedBefore.InstanceId, false, null, null, 0,
                checkedBefore.Summary, checkedBefore.Changes);
        }

        DrgModAddResult refresh;
        try
        {
            refresh = await mods.RefreshAsync(["all"], allowNetwork: true, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        progress?.Report(new ContentUpdateProgress("rebuild mods_P.pak"));
        DrgApplyResult applied;
        try
        {
            applied = await mods.ApplyAsync(force: false, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ApplyFailed,
                $"{refresh.Added.Count} mod(s) were refreshed but the pak rebuild failed: "
                    + exception.Message);
        }

        progress?.Report(new ContentUpdateProgress("done", 1));
        var names = refresh.Added.Select(mod => mod.Name).Order(StringComparer.Ordinal).ToArray();
        return new ContentUpdateResult(
            GameId,
            applied.Profile,
            names.Length > 0,
            null,
            applied.Sha256,
            names.Length,
            $"{names.Length} mod(s) refreshed and mods_P.pak rebuilt ({applied.Mods} mod(s), "
                + $"{applied.Size} bytes).",
            names);
    }

    private string ProfileOf()
    {
        try
        {
            return mods.List().Profile;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return "active";
        }
    }
}
