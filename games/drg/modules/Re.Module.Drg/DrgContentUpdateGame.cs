using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg;

/// <summary>DRG's content-update capability: the mod.io-backed entries of the named profile, or of
/// the active one when the caller names none. The check compares every recorded file id with the
/// catalogue without downloading content; apply refreshes those entries and then rebuilds
/// <c>mods_P.pak</c> when the named profile is the active one, so a reported update is mounted on
/// the next launch instead of only sitting in the library. A non-active profile is refreshed in
/// place and never silently swapped for the active profile. Steam still owns the game binary and
/// the module never touches it.</summary>
internal sealed class DrgContentUpdateGame(DrgMods mods, DrgProfiles profiles) : IContentUpdate
{
    public string GameId => DrgGameStatus.EcosystemId;

    public async Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var requested = string.IsNullOrWhiteSpace(instanceId);
        var profile = requested
            ? profiles.ActiveName ?? DrgProfiles.DefaultName
            : Reserve(instanceId);
        if (requested && profiles.TryRead(profile) is null)
            return Empty(profile);
        DrgModIoUpdateReport? report;
        try
        {
            var listing = await mods.CheckUpdatesAsync(profile, allowNetwork: true, ct)
                .ConfigureAwait(false);
            report = listing.Updates;
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not ContentUpdateException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.CheckFailed, exception.Message);
        }

        if (report is null || report.Checked == 0)
            return Empty(profile);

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
            profile,
            null,
            null,
            report.Updates > 0,
            report.Updates == 0
                ? $"{report.Checked} mod.io mod(s) in '{profile}' match the catalogue."
                : $"{report.Updates} of {report.Checked} mod.io mod(s) in '{profile}' have a "
                    + "newer file; applying rebuilds mods_P.pak.",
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

        var requested = string.IsNullOrWhiteSpace(request.InstanceId);
        var profile = requested
            ? profiles.ActiveName ?? DrgProfiles.DefaultName
            : Reserve(request.InstanceId);
        progress?.Report(new ContentUpdateProgress("check mod.io"));
        var checkedBefore = requested && profiles.TryRead(profile) is null
            ? Empty(profile)
            : await CheckAsync(profile, ct).ConfigureAwait(false);
        if (!checkedBefore.Available)
        {
            return new ContentUpdateResult(
                GameId, profile, false, null, null, 0,
                checkedBefore.Summary, checkedBefore.Changes);
        }

        DrgModAddResult refresh;
        try
        {
            refresh = await mods.RefreshAsync(profile, ["all"], allowNetwork: true, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        var names = refresh.Added.Select(mod => mod.Name).Order(StringComparer.Ordinal).ToArray();
        var active = profiles.ActiveName ?? DrgProfiles.DefaultName;
        if (!string.Equals(profile, active, StringComparison.Ordinal))
        {
            progress?.Report(new ContentUpdateProgress("done", 1));
            return new ContentUpdateResult(
                GameId,
                profile,
                names.Length > 0,
                null,
                null,
                names.Length,
                $"{names.Length} mod(s) refreshed in '{profile}'; mods_P.pak still belongs to the "
                    + $"active profile '{active}'. Switch with: rl drg profiles use {profile} --yes",
                names);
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
        return new ContentUpdateResult(
            GameId,
            profile,
            names.Length > 0,
            null,
            applied.Sha256,
            names.Length,
            $"{names.Length} mod(s) refreshed in '{profile}' and mods_P.pak rebuilt "
                + $"({applied.Mods} mod(s), {applied.Size} bytes).",
            names);
    }

    private static ContentUpdateCheck Empty(string profile) =>
        new(
            DrgGameStatus.EcosystemId,
            profile,
            null,
            null,
            false,
            $"No mod.io mods in '{profile}'.",
            []);

    /// <summary>Accepts only a profile that exists, so an update request can never fall back to
    /// whatever profile happens to be active.</summary>
    private string Reserve(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoInstance,
                "A DRG update request needs a profile name as its instance id.");
        }
        var exists = profiles.List().Any(candidate =>
            string.Equals(candidate.Name, instanceId, StringComparison.Ordinal));
        return exists
            ? instanceId
            : throw new ContentUpdateException(
                ContentUpdateErrorCodes.NoInstance,
                $"No DRG profile named '{instanceId}'.");
    }
}
