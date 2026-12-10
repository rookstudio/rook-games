using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria's content-update capability. Steam owns the game binary and the Workshop
/// item versions, and tModLoader publishes no installed-vs-latest pair Rook could diff, so the
/// check never claims an update is due. It does report whether a refresh is possible at all, and an
/// explicit apply runs the same Workshop refresh <c>rl terraria mods update</c> runs: one
/// <c>workshop_download_item</c> request, then the enabled set is rewritten.</summary>
internal sealed class TerrariaUpdateGame(TerrariaMods mods) : IGameUpdate
{
    public string GameId => TerrariaGameStatus.EcosystemId;

    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        IReadOnlyList<TerrariaMod> installed;
        try
        {
            installed = await mods.ListAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new UpdateException(UpdateErrorCodes.CheckFailed, exception.Message);
        }

        var workshop = installed.Count(mod => mod.WorkshopId is not null);
        return new GameUpdateCheck(
            GameId,
            ContentInstanceIds.Single,
            null,
            null,
            false,
            workshop == 0
                ? "No Workshop-installed mods; nothing for Steam to refresh."
                : $"{workshop} Workshop mod(s) installed. Steam keeps their version, so nothing is "
                    + "scheduled; a refresh is explicit: rl terraria mods update --allow-launch.",
            []);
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
                $"Terraria cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new UpdateException(
                UpdateErrorCodes.ConfirmationRequired,
                "Refreshing Workshop mods re-downloads files through Steam. Re-run with --yes.");
        }

        var relay = progress is null
            ? null
            : new Progress<TerrariaProgress>(report => progress.Report(
                new GameUpdateProgress(report.Stage, Math.Clamp(report.Fraction, 0, 1))));
        TerrariaModInstallResult result;
        try
        {
            result = await mods.UpdateAsync(relay, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new UpdateException(UpdateErrorCodes.ApplyFailed, exception.Message);
        }

        return new GameUpdateResult(
            GameId,
            ContentInstanceIds.Single,
            result.Requested.Count > 0,
            null,
            null,
            result.Requested.Count,
            $"{result.Requested.Count} Workshop mod(s) refreshed through Steam.",
            result.Warnings);
    }
}
