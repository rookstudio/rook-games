using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's content-update capability: the selected or named instance's resolved mod
/// set. The check is a pure plan against the current desired roots; apply records the pending
/// revision, lets reconciliation fetch the exact files, and only then promotes the generation.</summary>
internal sealed class MinecraftContentUpdateGame(
    MinecraftPlugin minecraft,
    Func<IStore> store,
    IReconciliationWorkflow? reconciliation) : IContentUpdate
{
    public string GameId => MinecraftReadiness.EcosystemId;

    public async Task<ContentUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(instanceId, ct).ConfigureAwait(false);
        var registry = minecraft.CreateModRegistry(store());
        var state = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (state.Requested.Count == 0)
        {
            return new ContentUpdateCheck(
                GameId, instance.Id, null, null, false, "No managed mods.", []);
        }

        PendingModRevision planned;
        try
        {
            planned = await registry.PlanAsync(
                    instance.Id,
                    state.Requested
                        .OrderBy(root => root.Provider, StringComparer.Ordinal)
                        .ThenBy(root => root.ProjectId, StringComparer.Ordinal)
                        .ToArray(),
                    ct)
                .ConfigureAwait(false);
        }
        catch (ModResolutionException exception)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.CheckFailed, exception.Message);
        }

        var changes = Changes(state.Active, planned.Lock);
        var available = state.Active is null || changes.Count > 0;
        return new ContentUpdateCheck(
            GameId,
            instance.Id,
            state.Active?.Recipe.Generation,
            planned.Recipe.Generation,
            available,
            available
                ? $"{changes.Count} managed mod change(s) available."
                : "Managed mods are current.",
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
                $"Minecraft cannot apply an update for '{request.GameId}'.");
        }
        if (!request.Confirmed)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ConfirmationRequired,
                "Updating mods writes files. Re-run with --yes to confirm.");
        }
        if (reconciliation is null)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ApplyFailed,
                "Minecraft mod updates need the reconciliation workflow.");
        }

        var instance = await ResolveInstanceAsync(request.InstanceId, ct).ConfigureAwait(false);
        var registry = minecraft.CreateModRegistry(store());
        var before = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (before.Requested.Count == 0)
        {
            return new ContentUpdateResult(
                GameId, instance.Id, false, before.Active?.Recipe.Generation,
                before.Active?.Recipe.Generation, 0, "No managed mods.", []);
        }
        PendingModRevision pending;
        try
        {
            pending = await registry.UpdateAllAsync(instance.Id, ct).ConfigureAwait(false);
        }
        catch (ModResolutionException exception)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        if (before.Active is { } active
            && string.Equals(
                active.Recipe.Generation, pending.Recipe.Generation, StringComparison.Ordinal))
        {
            await registry.ConfirmAppliedAsync(
                    instance.Id, pending.Lock.Revision, pending.Recipe.Generation, ct)
                .ConfigureAwait(false);
            return new ContentUpdateResult(
                GameId, instance.Id, false, active.Recipe.Generation,
                pending.Recipe.Generation, 0, "Managed mods are current.", []);
        }

        var changes = Changes(before.Active, pending.Lock);
        var reconcileProgress = progress is null
            ? null
            : new Progress<ReconcileProgress>(report => progress.Report(
                new ContentUpdateProgress(
                    report.CurrentStep ?? "reconcile",
                    report.TotalSteps == 0
                        ? null
                        : Math.Clamp((double)report.CompletedSteps / report.TotalSteps, 0, 1),
                    report.CompletedBytes,
                    report.TotalBytes)));
        ReconciliationApplyResult applied;
        try
        {
            applied = await reconciliation.InstallAsync(
                    new ReconciliationApplyRequest(
                        new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind),
                        ReconciliationSourceConsent.All,
                        []),
                    ct,
                    reconcileProgress)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentUpdateException(ContentUpdateErrorCodes.ApplyFailed, exception.Message);
        }

        if (!applied.Succeeded)
        {
            throw new ContentUpdateException(
                ContentUpdateErrorCodes.ApplyFailed,
                $"Reconciliation finished {applied.Status} with outcome {applied.Outcome}; "
                + $"{applied.Failed.Count} step(s) failed.");
        }

        await registry.ConfirmAppliedAsync(
                instance.Id, pending.Lock.Revision, pending.Recipe.Generation, ct)
            .ConfigureAwait(false);
        return new ContentUpdateResult(
            GameId,
            instance.Id,
            true,
            before.Active?.Recipe.Generation,
            pending.Recipe.Generation,
            applied.Applied,
            $"{changes.Count} managed mod change(s) applied.",
            changes);
    }

    private async Task<MinecraftInstance> ResolveInstanceAsync(
        string? instanceId,
        CancellationToken ct)
    {
        var registry = new MinecraftInstanceRegistry(store());
        var instance = string.IsNullOrWhiteSpace(instanceId)
            ? await registry.SelectedAsync(ct).ConfigureAwait(false)
            : await registry.GetAsync(instanceId, ct).ConfigureAwait(false);
        return instance ?? throw new ContentUpdateException(
            ContentUpdateErrorCodes.NoInstance,
            string.IsNullOrWhiteSpace(instanceId)
                ? "No Minecraft instance is selected."
                : $"Minecraft has no instance '{instanceId}'.");
    }

    private static IReadOnlyList<string> Changes(
        ResolvedModLock? active,
        ResolvedModLock planned)
    {
        var before = active?.Mods.ToDictionary(
            pin => Key(pin.Artifact), pin => pin.Artifact.FileId, StringComparer.Ordinal)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var changes = new List<string>();
        foreach (var pin in planned.Mods
                     .OrderBy(pin => Key(pin.Artifact), StringComparer.Ordinal))
        {
            var key = Key(pin.Artifact);
            if (before.TryGetValue(key, out var previous)
                && string.Equals(previous, pin.Artifact.FileId, StringComparison.Ordinal))
            {
                continue;
            }

            changes.Add(before.ContainsKey(key)
                ? $"{key}: {before[key]} -> {pin.Artifact.FileId}"
                : $"{key}: add {pin.Artifact.FileId}");
        }

        var plannedKeys = planned.Mods
            .Select(pin => Key(pin.Artifact))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var removed in before.Keys.Where(key => !plannedKeys.Contains(key))
                     .OrderBy(key => key, StringComparer.Ordinal))
        {
            changes.Add($"{removed}: remove");
        }

        return changes;
    }

    private static string Key(ModArtifact artifact) =>
        $"{artifact.Provider}:{artifact.ProjectId}";
}
