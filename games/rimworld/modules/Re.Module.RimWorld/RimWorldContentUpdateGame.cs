using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's managed content update: the Workshop items the launcher recorded. The check
/// compares each recorded publication stamp with the one Steam stores beside the downloaded item,
/// so it is local, read-only and cannot report an update Steam does not have. Apply re-downloads the
/// changed items through the Steam client and records the new stamps. Steam keeps the game binary;
/// the launcher never touches it.</summary>
internal sealed class RimWorldContentUpdateGame(RimWorldWorkspace workspace) : IContentUpdate
{
    public string GameId => RimWorldGameStatus.EcosystemId;

    public async Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        if (!workspace.ResolveInstall().Found)
        {
            return new ContentUpdateCheck(
                GameId,
                ContentInstanceIds.Single,
                null,
                null,
                false,
                "RimWorld is not installed, so there is no Workshop content to check.",
                []);
        }
        var installed = workspace.ListMods(includeInactive: true).Mods;
        var workshopCount = installed.Count(mod => mod.Source == RimWorldModSource.Workshop);
        var report = await workspace.Workshop.CheckAsync(installed, online: true, ct)
            .ConfigureAwait(false);
        var changes = report.Updates
            .OrderBy(update => update.PackageId, StringComparer.OrdinalIgnoreCase)
            .Select(update => $"{update.PackageId}: "
                + update.Recorded.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + " -> "
                + update.Current.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Concat(report.Warnings)
            .ToArray();
        return new ContentUpdateCheck(
            GameId,
            ContentInstanceIds.Single,
            null,
            null,
            report.Updates.Count > 0,
            report.Updates.Count == 0
                ? workshopCount == 0
                    ? "No Workshop content is installed for this launcher."
                    : report.CheckedOnline
                        ? "Every installed Workshop item is current."
                        : "Every recorded Workshop item is current; Steam metadata was unavailable."
                : $"{report.Updates.Count} Workshop item(s) have a newer Steam build.",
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
                $"RimWorld cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Refreshing Workshop mods downloads files through Steam. Re-run with --yes.");
        }
        if (!workspace.ResolveInstall().Found)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ApplyFailed,
                "RimWorld is not installed, so no Workshop content can be refreshed.");
        }

        var installed = workspace.ListMods(includeInactive: true).Mods;
        var before = await workspace.Workshop.CheckAsync(installed, online: true, ct)
            .ConfigureAwait(false);
        if (before.Updates.Count == 0)
        {
            return new ContentUpdateResult(
                GameId, ContentInstanceIds.Single, false, null, null, 0,
                before.Items.Count == 0
                    ? "No Workshop content is recorded for this launcher."
                    : "Every recorded Workshop item is current.",
                before.Warnings);
        }

        progress?.Report(new ContentUpdateProgress("ask Steam to download"));
        RimWorldWorkshopInstall result;
        try
        {
            // A platform apply is the user's explicit confirmation, and Steam is the only download
            // path this module has: the consent gate is the same one that lets an apply write.
            result = await workspace.Workshop.UpdateAsync(
                    installed, online: true, allowLaunch: true, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        if (result.Record is { } record)
        {
            try
            {
                workspace.SaveWorkshopRecord(record);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new ContentUpdateException(
                    ContentUpdateErrorCodes.ApplyFailed,
                    "The Workshop content downloaded but its record could not be written: "
                    + exception.Message);
            }
        }

        progress?.Report(new ContentUpdateProgress("record new stamps", 1));
        var applied = result.Installed
            .Select(item => item.PackageId)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new ContentUpdateResult(
            GameId,
            ContentInstanceIds.Single,
            applied.Length > 0,
            null,
            null,
            applied.Length,
            applied.Length == 0
                ? "Steam reported no changed Workshop item."
                : $"{applied.Length} Workshop item(s) refreshed. Run `rl rimworld mods sort`.",
            [.. result.Warnings]);
    }
}
