using System.Globalization;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Kernel;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's generation-aware content pack lifecycle. It keeps the durable pack desired
/// state and its generation history, delegates materialization to the same reconciliation and
/// deployment path pack import uses, and exposes the platform's typed lifecycle operations on the
/// game's single status contribution. Pins are durable policy state: a pinned pack refuses apply
/// and rollback until explicitly unpinned.</summary>
internal sealed class MinecraftPackLifecycle(
    Func<IStore> store,
    MinecraftPlugin minecraft,
    KernelWorkspace workspace,
    IReconciliationWorkflow reconciliation,
    MinecraftContentDeployment? deployment = null,
    ModrinthPackBrowser? browser = null,
    string? browserCache = null,
    InstanceIconStore? icons = null) : IContentPackLifecycle
{
    /// <inheritdoc />
    public string GameId => MinecraftPlugin.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentPackGeneration>> ListGenerationsAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var instances = new MinecraftInstanceRegistry(store());
        IReadOnlyList<MinecraftInstance> targets;
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            targets = await instances.ListAsync(ct).ConfigureAwait(false);
        }
        else
        {
            var instance = await instances.GetAsync(instanceId, ct).ConfigureAwait(false)
                ?? throw NoInstance(instanceId!);
            targets = [instance];
        }

        var packs = Registry();
        var generations = new List<ContentPackGeneration>();
        foreach (var instance in targets)
        {
            ct.ThrowIfCancellationRequested();
            var state = await packs.GetAsync(instance.Id, ct).ConfigureAwait(false);
            if (state is null)
                continue;
            foreach (var entry in state.Generations)
            {
                generations.Add(new ContentPackGeneration(
                    PackGenerationIdentity.PackId(entry.Provenance),
                    entry.Generation,
                    entry.Provenance.Version,
                    entry.Provenance.Digest,
                    entry.Provenance.Format,
                    Active: string.Equals(
                        entry.Generation, state.ActiveGeneration, StringComparison.Ordinal),
                    Previous: string.Equals(
                        entry.Generation, state.PreviousGeneration, StringComparison.Ordinal),
                    Pinned: entry.Pinned));
            }
        }
        return generations;
    }

    /// <inheritdoc />
    public async Task<ContentPackCheck> CheckAsync(
        string? instanceId,
        string packId,
        CancellationToken ct = default)
    {
        var loaded = await LoadPackAsync(instanceId, packId, ct).ConfigureAwait(false);
        var (instance, state, matching) = loaded;
        var current = state.ActiveEntry is { } active
            && string.Equals(
                PackGenerationIdentity.PackId(active.Provenance),
                packId,
                StringComparison.Ordinal)
                ? active
                : matching[^1];
        var pinned = current.Pinned;
        var currentVersion = current.Provenance.Version;
        if (!IsModrinth(current.Provenance))
        {
            return new ContentPackCheck(
                GameId,
                instance.Id,
                packId,
                currentVersion,
                null,
                false,
                pinned,
                "Minecraft pack is local or has no resolvable remote provider; recorded "
                + "generations remain listable and rollbackable.",
                []);
        }

        if (browser is null || browserCache is null)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.CheckFailed,
                "Checking a Modrinth Minecraft pack needs the pack browser, which this build did "
                + "not wire.");
        }

        ModpackVersion resolved;
        try
        {
            resolved = await browser.ResolveAsync(
                    current.Provenance.ProjectId,
                    version: null,
                    minecraftVersion: instance.GameVersion,
                    loader: LoaderTag(instance.Loader),
                    ct: ct)
                .ConfigureAwait(false);
        }
        catch (PackResolutionException exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.CheckFailed, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentPackException(ContentPackErrorCodes.CheckFailed, exception.Message);
        }

        var available = !string.Equals(resolved.VersionId, currentVersion, StringComparison.Ordinal);
        var changes = available
            ? new[] { $"{current.Provenance.ProjectId}: {currentVersion} -> {resolved.VersionId}" }
            : Array.Empty<string>();
        var summary = available
            ? $"Minecraft pack {DisplayName(current.Provenance)} {currentVersion} can move to "
                + $"{resolved.VersionId}{(pinned ? " (pinned)" : string.Empty)}."
            : $"Minecraft pack {DisplayName(current.Provenance)} {currentVersion} is up to date.";
        return new ContentPackCheck(
            GameId,
            instance.Id,
            packId,
            currentVersion,
            resolved.VersionId,
            available,
            pinned,
            summary,
            changes);
    }

    /// <inheritdoc />
    public async Task<ContentPackResult> PinAsync(
        ContentPackPinRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureGame(request.GameId);
        var loaded = await LoadPackAsync(request.InstanceId, request.PackId, ct)
            .ConfigureAwait(false);
        var (instance, state, matching) = loaded;
        var target = state.ActiveEntry ?? state.PendingEntry ?? matching[^1];
        var updated = await Registry()
            .PinAsync(instance.Id, request.PackId, request.Pinned, ct)
            .ConfigureAwait(false);
        var version = updated.Find(target.Generation)?.Provenance.Version
            ?? target.Provenance.Version;
        return new ContentPackResult(
            true,
            GameId,
            instance.Id,
            request.PackId,
            version,
            version,
            request.Pinned
                ? $"Pinned Minecraft pack {DisplayName(target.Provenance)}."
                : $"Unpinned Minecraft pack {DisplayName(target.Provenance)}.",
            [$"{request.PackId}: {(request.Pinned ? "pinned" : "unpinned")}"]);
    }

    /// <inheritdoc />
    public async Task<ContentPackResult> ApplyAsync(
        ContentPackApplyRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureGame(request.GameId);
        var loaded = await LoadPackAsync(request.InstanceId, request.PackId, ct)
            .ConfigureAwait(false);
        var (instance, state, matching) = loaded;
        if (!request.Confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                "Applying a Minecraft pack writes the instance; confirm the request first.");
        }

        if (state.ActiveEntry?.Pinned == true || state.PendingEntry?.Pinned == true)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.PackPinned,
                $"Minecraft pack '{request.PackId}' on instance '{instance.Id}' is pinned; "
                + "unpin it before applying another generation.");
        }

        if (!string.IsNullOrWhiteSpace(request.Generation))
        {
            var entry = state.Find(request.Generation)
                ?? throw GenerationMissing(request.Generation!);
            return await ApplyRecordedAsync(
                    instance, state, entry, request.AllowNetwork, progress, ct)
                .ConfigureAwait(false);
        }

        var current = state.ActiveEntry is { } active && string.Equals(
                PackGenerationIdentity.PackId(active.Provenance),
                request.PackId,
                StringComparison.Ordinal)
            ? active
            : state.PendingEntry is { } pending && string.Equals(
                PackGenerationIdentity.PackId(pending.Provenance),
                request.PackId,
                StringComparison.Ordinal)
                ? pending
                : matching[^1];
        if (IsModrinth(current.Provenance))
        {
            return await ApplyRemoteCoreAsync(
                    instance,
                    state,
                    request.PackId,
                    versionFilter: null,
                    request.AllowNetwork,
                    progress,
                    ct)
                .ConfigureAwait(false);
        }

        var target = state.PendingEntry is { } staged && string.Equals(
                PackGenerationIdentity.PackId(staged.Provenance),
                request.PackId,
                StringComparison.Ordinal)
            ? staged
            : state.Latest is { } latest && string.Equals(
                PackGenerationIdentity.PackId(latest.Provenance),
                request.PackId,
                StringComparison.Ordinal)
                ? latest
                : matching[^1];
        return await ApplyRecordedAsync(
                instance, state, target, request.AllowNetwork, progress, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentPackResult> RollbackAsync(
        ContentPackRollbackRequest request,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureGame(request.GameId);
        var loaded = await LoadPackAsync(request.InstanceId, request.PackId, ct)
            .ConfigureAwait(false);
        var (instance, state, _) = loaded;
        if (!request.Confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                "Rolling back a Minecraft pack writes the instance; confirm the request first.");
        }

        if (state.ActiveEntry?.Pinned == true || state.PendingEntry?.Pinned == true)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.PackPinned,
                $"Minecraft pack '{request.PackId}' on instance '{instance.Id}' is pinned; "
                + "unpin it before rolling back.");
        }

        PackGenerationEntry target;
        if (!string.IsNullOrWhiteSpace(request.Generation))
        {
            target = state.Find(request.Generation)
                ?? throw GenerationMissing(request.Generation!);
            if (string.Equals(
                    target.Generation, state.ActiveGeneration, StringComparison.Ordinal))
            {
                throw new ContentPackException(
                    ContentPackErrorCodes.GenerationMissing,
                    $"Minecraft pack generation '{target.Generation}' is already active.");
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(state.PreviousGeneration)
                || state.Find(state.PreviousGeneration) is not { } previous)
            {
                throw new ContentPackException(
                    ContentPackErrorCodes.GenerationMissing,
                    $"Minecraft pack '{request.PackId}' on instance '{instance.Id}' has no "
                    + "previous generation to roll back to.");
            }
            target = previous;
        }

        var fromVersion = state.ActiveEntry?.Provenance.Version;
        await MaterializeAsync(
                instance,
                target,
                allowNetwork: true,
                ContentPackErrorCodes.RollbackFailed,
                progress,
                ct)
            .ConfigureAwait(false);
        return new ContentPackResult(
            true,
            GameId,
            instance.Id,
            request.PackId,
            fromVersion,
            target.Provenance.Version,
            $"Rolled back Minecraft pack {DisplayName(target.Provenance)} "
            + $"{fromVersion ?? "none"} -> {target.Provenance.Version}.",
            [$"{target.Generation}: {fromVersion ?? "none"} -> {target.Provenance.Version}"]);
    }

    /// <summary>Resolves, downloads and applies the newest (or an exact) Modrinth version of the
    /// instance's recorded Modrinth pack. The pack operations update command routes here instead of
    /// carrying its own download/import logic.</summary>
    internal async Task<ContentPackResult> UpdateModrinthAsync(
        string instanceId,
        string? version,
        bool confirmed,
        bool allowNetwork,
        IProgress<ContentUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(instanceId, ct).ConfigureAwait(false);
        var state = await Registry().GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (state is null || state.Generations.Count == 0)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                $"Minecraft instance '{instance.Id}' records no pack state to update.");
        }

        var active = state.ActiveEntry ?? state.PendingEntry ?? state.Latest!;
        if (!IsModrinth(active.Provenance))
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                $"Minecraft instance '{instance.Id}' was not installed from Modrinth.");
        }

        var packId = PackGenerationIdentity.PackId(active.Provenance);
        if (!confirmed)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ConfirmationRequired,
                $"Updating the modpack of '{instance.Id}' writes the instance; confirm first.");
        }

        if (state.ActiveEntry?.Pinned == true || state.PendingEntry?.Pinned == true)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.PackPinned,
                $"Minecraft pack '{packId}' on instance '{instance.Id}' is pinned; unpin it "
                + "before updating.");
        }

        return await ApplyRemoteCoreAsync(
                instance,
                state,
                packId,
                version,
                allowNetwork,
                progress,
                ct)
            .ConfigureAwait(false);
    }

    private async Task<ContentPackResult> ApplyRemoteCoreAsync(
        MinecraftInstance instance,
        MinecraftPackDesiredState state,
        string packId,
        string? versionFilter,
        bool allowNetwork,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        var active = state.ActiveEntry ?? state.PendingEntry ?? state.Latest
            ?? throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                $"Minecraft instance '{instance.Id}' has no recorded pack '{packId}'.");
        if (!allowNetwork)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NetworkNotAllowed,
                "Updating a Modrinth Minecraft pack reads its catalogue and downloads its archive; "
                + "allow network access to proceed.");
        }

        if (browser is null || browserCache is null)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.ApplyFailed,
                "Modpack update is not available in this build.");
        }

        ModpackVersion resolved;
        try
        {
            resolved = await browser.ResolveAsync(
                    active.Provenance.ProjectId,
                    versionFilter,
                    instance.GameVersion,
                    LoaderTag(instance.Loader),
                    ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }

        if (string.IsNullOrWhiteSpace(versionFilter)
            && string.Equals(
                resolved.VersionId, active.Provenance.Version, StringComparison.Ordinal)
            && state.PendingEntry is null)
        {
            return new ContentPackResult(
                true,
                GameId,
                instance.Id,
                packId,
                active.Provenance.Version,
                active.Provenance.Version,
                $"Up to date: {active.Provenance.ProjectId} {active.Provenance.Version}.",
                []);
        }

        string archivePath;
        try
        {
            archivePath = await browser.DownloadAsync(resolved, browserCache, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }

        InspectedPack pack;
        try
        {
            pack = await PackArchive.InspectAsync(archivePath, null, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }

        // An update keeps the publisher's files but must never displace a person's own: a
        // user-owned override is dropped before the planner sees it, so the subtree it names stays
        // exactly as the person left it.
        pack = pack with
        {
            Overrides = pack.Overrides
                .Where(item => PackDesiredStatePlanner.Custody(item.Target)
                    == PackOverrideCustody.PublisherOwned)
                .ToArray(),
        };
        var projectId = string.IsNullOrWhiteSpace(resolved.ProjectId)
            ? active.Provenance.ProjectId
            : resolved.ProjectId;
        var provenance = new PackProvenance(
            "modrinth",
            projectId,
            resolved.VersionId,
            PublishedDigest(resolved.Hashes),
            resolved.Name);
        var fromVersion = active.Provenance.Version;
        icons?.ExtractFromArchive(instance.Id, archivePath);

        var packs = Registry();
        PendingPackRevision pending;
        try
        {
            pending = await packs.ImportAsync(
                    instance.Id,
                    pack,
                    new PackImportOptions(
                        AllowUserOwnedOverrides: false,
                        ReplaceExisting: true),
                    provenance,
                    ct)
                .ConfigureAwait(false);
        }
        catch (PackResolutionException exception)
        {
            throw new ContentPackException(ContentPackErrorCodes.ApplyFailed, exception.Message);
        }

        if (pending.Recipe.Overrides.Count > 0)
        {
            var steps = await packs.OverrideStepsAsync(instance.Id, pending.Recipe, ct)
                .ConfigureAwait(false);
            var staged = await reconciliation.StageOverridesAsync(
                    new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind),
                    archivePath,
                    steps,
                    ct)
                .ConfigureAwait(false);
            if (!staged.Succeeded)
            {
                throw new ContentPackException(
                    ContentPackErrorCodes.ApplyFailed,
                    "Staging the pack overrides failed; the previous generation remains active. "
                    + Failures(staged));
            }
        }

        await MaterializePendingAsync(
                instance,
                pending,
                allowNetwork: true,
                ContentPackErrorCodes.ApplyFailed,
                progress,
                ct)
            .ConfigureAwait(false);
        return new ContentPackResult(
            true,
            GameId,
            instance.Id,
            PackGenerationIdentity.PackId(provenance),
            fromVersion,
            provenance.Version,
            $"Updated Minecraft pack {projectId} {fromVersion} -> {provenance.Version}.",
            [$"{provenance.ProjectId}: {fromVersion} -> {provenance.Version}"]);
    }

    private async Task<ContentPackResult> ApplyRecordedAsync(
        MinecraftInstance instance,
        MinecraftPackDesiredState state,
        PackGenerationEntry entry,
        bool allowNetwork,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        var fromVersion = state.ActiveEntry?.Provenance.Version;
        if (string.Equals(entry.Generation, state.ActiveGeneration, StringComparison.Ordinal)
            && state.PendingEntry is null)
        {
            return new ContentPackResult(
                true,
                GameId,
                instance.Id,
                PackGenerationIdentity.PackId(entry.Provenance),
                fromVersion,
                entry.Provenance.Version,
                $"Minecraft pack generation '{entry.Generation}' is already active.",
                []);
        }

        await MaterializeAsync(
                instance,
                entry,
                allowNetwork,
                ContentPackErrorCodes.ApplyFailed,
                progress,
                ct)
            .ConfigureAwait(false);
        return new ContentPackResult(
            true,
            GameId,
            instance.Id,
            PackGenerationIdentity.PackId(entry.Provenance),
            fromVersion,
            entry.Provenance.Version,
            $"Applied Minecraft pack {DisplayName(entry.Provenance)} "
            + $"{fromVersion ?? "none"} -> {entry.Provenance.Version}.",
            [$"{entry.Generation}: {fromVersion ?? "none"} -> {entry.Provenance.Version}"]);
    }

    private async Task MaterializeAsync(
        MinecraftInstance instance,
        PackGenerationEntry entry,
        bool allowNetwork,
        string failureCode,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        if (entry.Recipe.Downloads.Count > 0 && !allowNetwork)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NetworkNotAllowed,
                "Applying this Minecraft pack generation needs network access to fetch its "
                + "declared downloads.");
        }

        var pending = await Registry().PrepareApplyAsync(instance.Id, entry.Generation, ct)
            .ConfigureAwait(false);
        await MaterializePendingAsync(instance, pending, allowNetwork, failureCode, progress, ct)
            .ConfigureAwait(false);
    }

    private async Task MaterializePendingAsync(
        MinecraftInstance instance,
        PendingPackRevision pending,
        bool allowNetwork,
        string failureCode,
        IProgress<ContentUpdateProgress>? progress,
        CancellationToken ct)
    {
        var reconcileProgress = progress is null
            ? null
            : new Progress<ReconcileProgress>(report => progress.Report(
                new ContentUpdateProgress(
                    report.CurrentStep ?? "reconcile",
                    report.TotalSteps == 0
                        ? null
                        : Math.Clamp(
                            (double)report.CompletedSteps / report.TotalSteps, 0, 1),
                    report.CompletedBytes,
                    report.TotalBytes)));
        ReconciliationApplyResult applied;
        try
        {
            applied = await reconciliation.InstallAsync(
                    new ReconciliationApplyRequest(
                        new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind),
                        allowNetwork
                            ? ReconciliationSourceConsent.All
                            : new ReconciliationSourceConsent(false, []),
                        []),
                    ct,
                    reconcileProgress)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentPackException(failureCode, exception.Message);
        }

        if (!applied.Succeeded)
        {
            throw new ContentPackException(
                failureCode,
                $"Reconciliation finished {applied.Status} with outcome {applied.Outcome}; "
                + $"{applied.Failed.Count} step(s) failed: {Failures(applied)}");
        }

        if (deployment is not null)
        {
            try
            {
                var plan = await deployment.PlanAsync(
                        instance.Id, ContentDeploymentMethods.Copy, ct)
                    .ConfigureAwait(false);
                await deployment.ApplyAsync(
                    new ContentDeploymentRequest(
                        instance.Id,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: plan.PlanHash),
                    progress: null,
                    ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                throw new ContentPackException(failureCode, exception.Message);
            }
        }

        try
        {
            await PackAssetDelivery.SeedAsync(workspace, instance.StorageRoot, pending.Recipe, ct)
                .ConfigureAwait(false);
            await Registry()
                .ConfirmAppliedAsync(
                    instance.Id, pending.State.Revision, pending.Recipe.Generation, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is PackActivationException
            or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ContentPackException(failureCode, exception.Message);
        }

        progress?.Report(new ContentUpdateProgress("complete", 1, 1, 1));
    }

    private async Task<(MinecraftInstance Instance, MinecraftPackDesiredState State,
        IReadOnlyList<PackGenerationEntry> Matching)> LoadPackAsync(
        string? instanceId,
        string packId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(packId))
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                "A Minecraft pack lifecycle request must name a pack id.");
        }

        var instance = await ResolveInstanceAsync(instanceId, ct).ConfigureAwait(false);
        var state = await Registry().GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (state is null || state.Generations.Count == 0)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                $"Minecraft instance '{instance.Id}' has no recorded pack '{packId}'.");
        }

        var matching = state.Generations
            .Where(entry => string.Equals(
                PackGenerationIdentity.PackId(entry.Provenance),
                packId,
                StringComparison.Ordinal))
            .ToArray();
        if (matching.Length == 0)
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoPack,
                $"Minecraft instance '{instance.Id}' has no recorded pack '{packId}'.");
        }
        return (instance, state, matching);
    }

    private async Task<MinecraftInstance> ResolveInstanceAsync(
        string? instanceId,
        CancellationToken ct)
    {
        var instances = new MinecraftInstanceRegistry(store());
        var instance = string.IsNullOrWhiteSpace(instanceId)
            ? await instances.SelectedAsync(ct).ConfigureAwait(false)
            : await instances.GetAsync(instanceId, ct).ConfigureAwait(false);
        return instance ?? throw NoInstance(instanceId);
    }

    private MinecraftPackRegistry Registry() =>
        minecraft.PackRegistry(logical => WorldFileExists(workspace.World, logical));

    private void EnsureGame(string? gameId)
    {
        if (!string.Equals(gameId, GameId, StringComparison.Ordinal))
        {
            throw new ContentPackException(
                ContentPackErrorCodes.NoCapability,
                $"Minecraft's pack lifecycle serves '{GameId}', not '{gameId}'.");
        }
    }

    private static ContentPackException NoInstance(string? instanceId) => new(
        ContentPackErrorCodes.NoInstance,
        string.IsNullOrWhiteSpace(instanceId)
            ? "No Minecraft instance is selected."
            : $"Minecraft has no instance '{instanceId}'.");

    private static ContentPackException GenerationMissing(string generation) => new(
        ContentPackErrorCodes.GenerationMissing,
        $"Minecraft has no recorded pack generation '{generation}'.");

    private static bool IsModrinth(PackProvenance provenance) =>
        string.Equals(provenance.Format, "modrinth", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(provenance.ProjectId);

    private static string DisplayName(PackProvenance provenance) =>
        string.IsNullOrWhiteSpace(provenance.Name) ? provenance.ProjectId : provenance.Name!;

    private static string? LoaderTag(MinecraftLoader? loader) => loader?.Uid switch
    {
        WellKnownUids.Fabric => "fabric",
        WellKnownUids.Quilt => "quilt",
        WellKnownUids.Forge => "forge",
        WellKnownUids.NeoForge => "neoforge",
        WellKnownUids.LiteLoader => "liteloader",
        _ => null,
    };

    private static string PublishedDigest(IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var algorithm in new[] { "sha512", "sha256", "sha1" })
        {
            if (hashes.TryGetValue(algorithm, out var value) && value.Length != 0)
                return algorithm + ":" + value.ToLower(CultureInfo.InvariantCulture);
        }
        return string.Empty;
    }

    private static string Failures(ReconciliationApplyResult result) =>
        result.Failed.Count == 0
            ? "none"
            : string.Join(
                "; ",
                result.Failed.Select(failure => $"{failure.Step.Value}: {failure.Code}"));

    private static bool WorldFileExists(string world, string logicalTarget)
    {
        var segments = logicalTarget.Split(
            ['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length != 0 && File.Exists(Path.Combine([world, .. segments]));
    }
}
