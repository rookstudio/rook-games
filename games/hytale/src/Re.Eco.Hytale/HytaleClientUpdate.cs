using System.Globalization;
using Re.GameKit;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>Hytale's client update capability. The installed version comes from the launcher
/// marker, the available version from the official patch/build sources or a stored mirror, and
/// apply prefers the official differential route before replacing the tree with a full archive.
/// It never patches the client binary and never moves mod content.</summary>
public sealed class HytaleClientUpdate(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors mirrors) : IGameUpdate
{
    /// <inheritdoc />
    public string GameId => HytaleClientLocation.GameId;

    /// <inheritdoc />
    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var install = await HytaleClientLocation.FindAsync(game, installer, instanceId, ct)
            .ConfigureAwait(false)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Hytale is not installed. Run: rl hytale install --allow-download");

        var marker = HytaleClientLocation.Marker(install);
        var installed = HytaleClientLocation.InstalledVersion(install);
        if (marker?.PendingBuild is { } pending)
        {
            // A pending marker is local evidence: it must be visible even when every source is
            // offline. Apply resolves the route (or falls back to a full archive) later.
            var pendingLabel = marker.PendingVersion
                ?? pending.ToString(CultureInfo.InvariantCulture);
            return new GameUpdateCheck(
                GameId,
                install.Instance?.Id,
                installed,
                pendingLabel,
                Available: true,
                Mandatory: false,
                $"Hytale {install.Patchline}: an update to build {pending} "
                    + $"({pendingLabel}) is pending from build "
                    + $"{marker.Build?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}.")
            {
                Source = "local",
                Detail =
                    $"An update to build {pending} was interrupted; the tree records build "
                    + $"{marker.Build?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}. "
                    + "Apply verifies the tree baseline and resumes from the last recorded build.",
                Changes =
                [
                    "Apply resumes the interrupted update; it never continues a chain over a "
                        + "tree that no longer matches the marker baseline.",
                    "If the tree does not match, apply installs the full archive instead.",
                ],
            };
        }

        var resolution = await ResolveAsync(install, marker, requested: null, ct)
            .ConfigureAwait(false);
        var available = resolution.AvailableVersion ?? installed ?? "unknown";
        var changes = new List<string>();
        if (resolution.PatchPlan is { } plan)
        {
            changes.Add(
                $"Applies {plan.Steps.Count} {resolution.Source} differential patch step(s) from build "
                + $"{plan.FromBuild} to {plan.TargetBuild}; this is not a full reinstall.");
            changes.Add(
                "Every patch is downloaded before the first write; an interrupted chain resumes "
                + "from the last recorded build.");
        }
        else
        {
            changes.Add(
                "Replaces the client with the full archive the source offers; this is not a differential "
                + "patch.");
        }

        changes.Add("UserData stays outside the replaced client tree and is preserved.");
        var detail = resolution.Detail;
        if (marker?.PendingBuild is { } pendingDetail)
        {
            detail = Prefix(
                detail,
                $"An update to build {pendingDetail} was interrupted; the tree records build "
                + $"{marker.Build?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}. Apply "
                + "resumes from that recorded build.");
        }

        return new GameUpdateCheck(
            GameId,
            install.Instance?.Id,
            installed,
            available,
            resolution.UpdateAvailable,
            Mandatory: false,
            Summary(install, installed, resolution, resolution.UpdateAvailable))
        {
            Source = resolution.Source,
            Detail = detail,
            Changes = changes,
        };
    }

    /// <inheritdoc />
    public async Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Updating the Hytale client writes its files; re-run with confirmation.");
        }

        if (!request.AllowDownload)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.DownloadNotAllowed,
                "A Hytale client update downloads client bytes; pass --allow-download.");
        }

        var install = await HytaleClientLocation.FindAsync(game, installer, request.InstanceId, ct)
            .ConfigureAwait(false)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Hytale is not installed. Run: rl hytale install --allow-download");
        if (!install.Owned)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                $"The selected tree '{install.GameDirectory}' is not the launcher-managed official "
                + "layout, so the launcher will not replace it. Run: rl hytale install --force "
                + "--allow-download for a launcher-owned tree.");
        }

        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (status.Running)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.GameRunning,
                "Hytale is running; close the client before updating its files.");
        }

        var marker = HytaleClientLocation.Marker(install);
        var from = HytaleClientLocation.InstalledVersion(install);
        if (marker?.PendingBuild is null
            && request.Version is { Length: > 0 } already
            && (Same(already, from)
                || (Numeric(already) is { } requestedBuild
                    && requestedBuild == HytaleClientLocation.DisplayBuild(install))))
        {
            return new GameUpdateResult(
                GameId,
                install.Instance?.Id,
                Updated: false,
                from,
                from,
                $"The Hytale {install.Patchline} client already holds '{already}'; no update was "
                + "applied.")
            {
                Steps = ["resolved"],
            };
        }

        Resolution resolution;
        try
        {
            resolution = await ResolveAsync(install, marker, request.Version, ct)
                .ConfigureAwait(false);
        }
        catch (GameUpdateException exception) when (
            exception.Code == GameUpdateErrorCodes.CheckFailed && request.Version is null)
        {
            // No signed-in session answered, but the device-code downloader can still install the
            // current build. This is the historic path and remains the fallback, never a guess.
            return await ApplyFullFromDeviceFlowAsync(
                install, from, exception.Message, progress, ct).ConfigureAwait(false);
        }

        if (resolution.PatchPlan is { } patchPlan)
        {
            return await ApplyPatchPlanAsync(
                install, marker, patchPlan, from, resolution, progress, ct)
                .ConfigureAwait(false);
        }

        if (!resolution.UpdateAvailable && request.Version is null)
        {
            var steps = new List<string> { "resolved" };
            if (marker?.PendingBuild is { } pending
                && pending <= (HytaleClientLocation.InstalledBuild(install) ?? 0))
            {
                using var markerLock = installer.AcquireOperationLock();
                await HytaleClientMarker.WriteAsync(
                    HytaleClientMarker.PathFor(install.GameDirectory),
                    marker.ClearPending(),
                    ct).ConfigureAwait(false);
                steps.Add("cleared-pending");
            }

            return new GameUpdateResult(
                GameId,
                install.Instance?.Id,
                Updated: false,
                from,
                from,
                $"The Hytale {install.Patchline} client is already {from}; no update was applied.")
            {
                Steps = steps,
                Warnings = resolution.Warnings,
            };
        }

        if (resolution.Release is null)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VersionUnsupported,
                $"Hytale {install.Patchline} cannot install version '{request.Version}': no "
                + "configured source publishes a matching full build. Run: rl game versions list "
                + "--game eco:hytale");
        }

        return await ApplyFullAsync(
            install, resolution, from, progress, ct).ConfigureAwait(false);
    }

    private async Task<GameUpdateResult> ApplyPatchPlanAsync(
        HytaleClientInstall install,
        HytaleClientMarker? marker,
        HytalePatchPlan plan,
        string? from,
        Resolution resolution,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        using var updateLock = installer.AcquireOperationLock();
        if (marker is null)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                "The differential patch route needs the launcher marker to record each completed "
                + "step. Run a full update instead: " + HytaleClientLocation.UpdateCommand);
        }

        if (marker.Files.Count == 0 || plan.Steps.Count == 0)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                "The launcher marker has no file baseline, so the installed tree cannot be "
                + "proven to match the patch start. Run a full update instead: "
                + HytaleClientLocation.UpdateCommand);
        }

        var comparison = await HytaleClientMarker.CompareAsync(
            install.GameDirectory, marker.Files, ct).ConfigureAwait(false);
        if (!comparison.Complete)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                $"The installed Hytale tree no longer matches the marker baseline for build "
                + $"{marker.Build?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} "
                + $"({comparison.Findings.Count} finding(s)). A patch chain cannot continue over "
                + "a partial tree; run: " + HytaleClientLocation.UpdateCommand
                + " to verify and install the full archive.");
        }

        var patches = new List<(HytalePatchStep Step, string Path, string? Signature)>(plan.Steps.Count);
        long totalBytes = 0;
        foreach (var step in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new GameUpdateProgress(
                $"download {step.From}->{step.To}", 0, plan.Steps.Count));
            VerifiedContent content;
            try
            {
                content = await installer.DownloadPatchAsync(
                    step,
                    progress is null ? null : new PatchBytesProgress(progress),
                    ct).ConfigureAwait(false);
            }
            catch (ContentException exception)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.ApplyFailed,
                    $"The differential patch {step.From}->{step.To} could not be downloaded: "
                    + exception.Message);
            }
            if (content.Bytes <= 0)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.ApplyFailed,
                    $"The differential patch {step.From}->{step.To} downloaded no bytes.");
            }

            var signature = await installer.DownloadPatchSignatureAsync(step, ct)
                .ConfigureAwait(false);
            totalBytes += content.Bytes;
            if (totalBytes > HytalePatches.MaxPatchChainBytes)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.ApplyFailed,
                    $"The differential patch chain exceeds {HytalePatches.MaxPatchChainBytes} bytes; "
                    + "refusing to download the whole chain. Run a full update instead: "
                    + HytaleClientLocation.UpdateCommand);
            }

            patches.Add((step, content.Path, signature));
        }

        var targetVersion = plan.TargetVersion
            ?? plan.TargetBuild.ToString(CultureInfo.InvariantCulture);
        marker = marker.WithPending(plan.TargetBuild, targetVersion);
        await HytaleClientMarker.WriteAsync(
            HytaleClientMarker.PathFor(install.GameDirectory), marker, ct)
            .ConfigureAwait(false);

        var steps = new List<string> { "resolved", "downloaded" };
        var finalVersion = targetVersion;
        try
        {
            for (var index = 0; index < patches.Count; index++)
            {
                var (step, path, signature) = patches[index];
                progress?.Report(new GameUpdateProgress(
                    $"patch {index + 1}/{patches.Count}", index, patches.Count,
                    (double)index / patches.Count));
                await installer.ApplyPatchAsync(
                    path, signature, install.Patchline, step, null, ct).ConfigureAwait(false);
                var label = step.VersionName
                    ?? step.To.ToString(CultureInfo.InvariantCulture);
                // The marker is the journal: record the completed build and its fresh baseline
                // before starting the next step, so an interruption resumes from a proven tree.
                var baseline = await HytaleClientMarker.BaselineAsync(
                    install.GameDirectory, ct).ConfigureAwait(false);
                marker = marker with
                {
                    Version = label,
                    Build = step.To,
                    Sha256 = null,
                    Source = resolution.Source,
                    InstalledAt = DateTimeOffset.UtcNow,
                    Files = baseline,
                };
                await HytaleClientMarker.WriteAsync(
                    HytaleClientMarker.PathFor(install.GameDirectory), marker, ct)
                    .ConfigureAwait(false);
                steps.Add($"patch {step.From}->{step.To}");
            }

            finalVersion = plan.TargetVersion ?? marker.Version;
            marker = marker with
            {
                Version = finalVersion,
                Build = plan.TargetBuild,
                Sha256 = null,
                Source = resolution.Source,
                InstalledAt = DateTimeOffset.UtcNow,
            };
            marker = marker.ClearPending();
            await HytaleClientMarker.WriteAsync(
                HytaleClientMarker.PathFor(install.GameDirectory), marker, ct)
                .ConfigureAwait(false);
            steps.Add("recorded");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HytaleException or ContentException or IOException
                or UnauthorizedAccessException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                $"The Hytale differential update stopped at build "
                + $"{marker.Build?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}: "
                + $"{exception.Message} The tree is marked as an interrupted update; run: "
                + HytaleClientLocation.UpdateCommand
                + " (it verifies the tree and installs the full archive when the chain cannot "
                + "continue).");
        }

        if (install.Instance is { } instance)
        {
            await game.UpdateClientVersionAsync(
                instance.Id, plan.TargetBuild, finalVersion, ct).ConfigureAwait(false);
        }

        var updated = plan.FromBuild != plan.TargetBuild
            || !string.Equals(from, finalVersion, StringComparison.Ordinal);
        return new GameUpdateResult(
            GameId,
            install.Instance?.Id,
            updated,
            from,
            finalVersion,
            updated
                ? $"Updated the Hytale {install.Patchline} client from {from ?? "an unknown build"} "
                    + $"(build {plan.FromBuild}) to {finalVersion} (build {plan.TargetBuild}) with "
                    + $"{patches.Count} differential patch step(s)."
                : $"The Hytale {install.Patchline} client is already {finalVersion} (build "
                    + $"{plan.TargetBuild}); the patch chain was reapplied.")
        {
            Steps = steps,
            Warnings =
            [
                .. resolution.Warnings,
                "Differential patches were applied over the installed client tree; UserData is "
                    + "outside that tree and was preserved.",
            ],
        };
    }

    private async Task<GameUpdateResult> ApplyFullAsync(
        HytaleClientInstall install,
        Resolution resolution,
        string? from,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        var stages = new List<string>();
        var gate = new object();
        var installProgress = new InstallProgress(progress, stages, gate);
        HytaleInstallResult result;
        try
        {
            result = resolution.Mirror is { } mirror
                ? await installer.InstallFromMirrorAsync(
                    mirror,
                    install.Patchline,
                    resolution.Release!.Version,
                    force: true,
                    installProgress,
                    ct).ConfigureAwait(false)
                : await installer.InstallAsync(
                    new HytaleInstallRequest(install.Patchline, Force: true),
                    signIn =>
                    {
                        lock (gate)
                        {
                            stages.Add("sign-in");
                        }

                        progress?.Report(new GameUpdateProgress(
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"sign-in: {signIn.VerificationUriComplete} "
                                    + $"(code {signIn.UserCode})")));
                        return Task.CompletedTask;
                    },
                    installProgress,
                    ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            throw new GameUpdateException(GameUpdateErrorCodes.ApplyFailed, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                $"The Hytale client update failed: {exception.Message}");
        }

        var steps = new List<string> { "resolved" };
        var cached = false;
        lock (gate)
        {
            if (stages.Contains("sign-in"))
                steps.Add("signed-in");
            cached = stages.Contains("cached");
        }

        steps.Add(cached ? "cached" : "downloaded");
        steps.Add(resolution.Mirror is null || resolution.Release?.DownloadUri.AbsolutePath
            .EndsWith(".zip", StringComparison.OrdinalIgnoreCase) == true
            ? "extracted"
            : "butler-applied");
        steps.Add("promoted");
        steps.Add("recorded");
        steps.Add("full-archive");

        if (install.Instance is { } instance)
        {
            await game.UpdateClientVersionAsync(
                instance.Id, result.Build, result.Version, ct).ConfigureAwait(false);
        }

        var updated = !string.Equals(from, result.Version, StringComparison.Ordinal);
        var warnings = new List<string>(resolution.Warnings)
        {
            "The full archive path replaced the client tree; UserData stayed outside it and was "
                + "preserved.",
        };
        if (resolution.PatchPlan is null && resolution.PatchFailure is { } failure)
            warnings.Add(failure);
        if (resolution.Release is { } release
            && HytaleInstaller.NumericBuild(release.Version) is null
            && release.Build is null)
        {
            warnings.Add(
                "This source published no numeric build id; a future differential update may "
                + "need to resolve it from the display version.");
        }

        var source = resolution.Mirror is null
            ? "official"
            : $"mirror '{resolution.Mirror.Name}'";
        return new GameUpdateResult(
            GameId,
            install.Instance?.Id,
            updated,
            from,
            result.Version,
            updated
                ? $"Updated the Hytale {install.Patchline} client from {from ?? "an unknown build"} "
                    + $"to {result.Version} from the {source}."
                : $"The Hytale {install.Patchline} client is already {result.Version}; the archive "
                    + $"from the {source} was reinstalled.")
        {
            Steps = steps,
            Warnings = warnings,
        };
    }

    private async Task<GameUpdateResult> ApplyFullFromDeviceFlowAsync(
        HytaleClientInstall install,
        string? from,
        string reason,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        var stages = new List<string>();
        var gate = new object();
        HytaleInstallResult result;
        try
        {
            result = await installer.InstallAsync(
                new HytaleInstallRequest(install.Patchline, Force: true),
                signIn =>
                {
                    lock (gate)
                    {
                        stages.Add("sign-in");
                    }

                    progress?.Report(new GameUpdateProgress(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"sign-in: {signIn.VerificationUriComplete} "
                                + $"(code {signIn.UserCode})")));
                    return Task.CompletedTask;
                },
                new InstallProgress(progress, stages, gate),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed, reason + " " + exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                $"The Hytale client update failed: {exception.Message}");
        }

        var steps = new List<string> { "resolved", "sign-in", "downloaded", "extracted", "promoted", "recorded", "full-archive" };
        var updated = !string.Equals(from, result.Version, StringComparison.Ordinal);
        if (install.Instance is { } instance)
        {
            await game.UpdateClientVersionAsync(
                instance.Id, result.Build, result.Version, ct).ConfigureAwait(false);
        }

        return new GameUpdateResult(
            GameId,
            install.Instance?.Id,
            updated,
            from,
            result.Version,
            updated
                ? $"Updated the Hytale {install.Patchline} client from {from ?? "an unknown build"} "
                    + $"to {result.Version} from the official full archive."
                : $"The Hytale {install.Patchline} client is already {result.Version}; the "
                    + "official full archive was reinstalled.")
        {
            Steps = steps,
            Warnings =
            [
                "No signed-in patch session was available, so the official device-code full "
                    + "archive path was used.",
                "UserData is outside the replaced tree and is preserved.",
            ],
        };
    }

    private async Task<Resolution> ResolveAsync(
        HytaleClientInstall install,
        HytaleClientMarker? marker,
        string? requested,
        CancellationToken ct)
    {
        var installed = HytaleClientLocation.InstalledVersion(install);
        var installedBuild = HytaleClientLocation.InstalledBuild(install);
        var failures = new List<string>();
        var warnings = new List<string>();
        HytalePatchRelease? latest = null;

        try
        {
            latest = await installer.ResolveLatestBuildAsync(install.Patchline, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            failures.Add("The official Hytale source timed out.");
        }
        catch (Exception exception) when (
            exception is HytaleException or ContentException or HttpRequestException
                or IOException)
        {
            failures.Add(exception.Message);
        }

        if (latest is not null && installedBuild is null && !string.IsNullOrWhiteSpace(installed))
        {
            try
            {
                var history = await installer.ResolvePatchHistoryAsync(install.Patchline, ct)
                    .ConfigureAwait(false);
                var match = history.FirstOrDefault(step => Same(step.VersionName, installed));
                if (match is not null)
                {
                    installedBuild = match.To;
                    warnings.Add(
                        $"The install had no numeric build id; build {match.To} was resolved from "
                        + $"the recorded display version '{installed}'.");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                failures.Add("The official Hytale patch source timed out.");
            }
            catch (Exception exception) when (
                exception is HytaleException or ContentException or HttpRequestException
                    or IOException)
            {
                failures.Add(exception.Message);
            }
        }

        var targetBuild = Numeric(requested);
        var targetVersion = targetBuild is null && !string.IsNullOrWhiteSpace(requested)
            ? requested.Trim()
            : null;
        if (targetBuild is null && targetVersion is null && marker?.PendingBuild is { } pending)
            targetBuild = pending;

        var patchFailure = latest is not null && installedBuild is not null
            ? null
            : installedBuild is null
                ? "The installed tree has no numeric build id, so the differential patch route "
                    + "could not be used."
                : "The official patch source did not answer.";
        IReadOnlyList<HytaleMirror> stored;
        try
        {
            stored = await mirrors.ListAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            stored = [];
            failures.Add($"Stored mirrors could not be read: {exception.Message}");
        }

        if (latest is not null && installedBuild is { } currentOfficial
            && !(currentOfficial < latest.Build || targetBuild > currentOfficial))
        {
            return new Resolution(
                "official",
                latest.VersionName ?? latest.Build.ToString(CultureInfo.InvariantCulture),
                latest.Build,
                currentOfficial,
                null,
                null,
                null,
                $"The installed build {currentOfficial} is not older than the official build "
                    + $"{latest.Build}.",
                warnings,
                UpdateAvailable: false,
                PatchFailure: null);
        }

        if (installedBuild is { } current
            && (latest is null || current < latest.Build || targetBuild > current))
        {
            var targetSpec = targetVersion
                ?? targetBuild?.ToString(CultureInfo.InvariantCulture)
                ?? (latest is null
                    ? null
                    : latest.Build.ToString(CultureInfo.InvariantCulture));
            var official = new HytaleOfficialPatchSource(installer, install.Patchline);
            var mirrorSources = stored
                .Select(mirror => (Mirror: mirror, Source: installer.MirrorSource(
                    mirror, install.Patchline)))
                .ToArray();
            var sources = new List<IArtifactPatchSource>(mirrorSources.Length + 1) { official };
            sources.AddRange(mirrorSources.Select(item => item.Source));
            try
            {
                var artifact = await new ArtifactPatchResolver(sources)
                    .ResolveAsync(
                        current.ToString(CultureInfo.InvariantCulture),
                        targetSpec,
                        ct)
                    .ConfigureAwait(false);
                HytalePatchPlan? native = null;
                var sourceKind = "official";
                var sourceDetail = "official";
                HytaleMirror? mirrorUsed = null;
                if (official.TryGetNativePlan(artifact, out var officialPlan))
                {
                    native = officialPlan;
                }
                else
                {
                    foreach (var (mirror, source) in mirrorSources)
                    {
                        if (!source.TryGetNativePlan(artifact, out var mirrorPlan))
                            continue;
                        native = mirrorPlan;
                        sourceKind = "mirror";
                        sourceDetail = $"mirror '{mirror.Name}'";
                        mirrorUsed = mirror;
                        break;
                    }
                }

                if (native is null)
                {
                    var steps = artifact.Steps
                        .Select(step => new HytalePatchStep(
                            int.Parse(
                                step.From,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture),
                            int.Parse(
                                step.To,
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture),
                            step.Url,
                            PwrHead: null,
                            Sig: step.SignatureUrl,
                            VersionName: null,
                            Headers: artifact.Headers))
                        .ToArray();
                    native = new HytalePatchPlan(
                        install.Patchline,
                        int.Parse(
                            artifact.BaselineVersion,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture),
                        steps);
                    sourceKind = "mirror";
                    sourceDetail = "artifact";
                }

                if (native.TargetBuild > current)
                {
                    var available = native.TargetVersion
                        ?? (latest is not null && native.TargetBuild == latest.Build
                            ? latest.VersionName
                            : null)
                        ?? native.TargetBuild.ToString(CultureInfo.InvariantCulture);
                    warnings.Add(
                        $"The {sourceDetail} route is {native.Steps.Count} patch step(s): build "
                        + $"{current} -> {native.TargetBuild}.");
                    if (marker?.PendingBuild is { } pendingTarget
                        && pendingTarget > current)
                    {
                        warnings.Add(
                            $"An interrupted update to build {pendingTarget} is recorded; the "
                            + "route resumes from the last completed build.");
                    }

                    return new Resolution(
                        sourceKind,
                        available,
                        native.TargetBuild,
                        current,
                        native,
                        null,
                        mirrorUsed,
                        $"Build {current} -> {native.TargetBuild} via {native.Steps.Count} "
                            + $"{sourceDetail} differential patch step(s).",
                        warnings,
                        UpdateAvailable: true,
                        PatchFailure: null);
                }

                patchFailure = $"The differential patch route did not advance past build {current}.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HytaleException or HttpRequestException or IOException
                    or ArtifactSourceException)
            {
                failures.Add(exception.Message);
                patchFailure = $"The differential patch route failed: {exception.Message}";
            }
        }

        try
        {
            var release = await installer.ResolveLatestAsync(install.Patchline, ct)
                .ConfigureAwait(false);
            var matches = requested is null
                || Same(requested, release.Version)
                || Numeric(requested) == release.Build;
            if (matches)
            {
                var differs = requested is not null
                    || !Same(installed, release.Version)
                    || (installedBuild is { } installedNumber
                        && release.Build is { } availableNumber
                        && installedNumber < availableNumber);
                return new Resolution(
                    "official",
                    release.Version,
                    release.Build,
                    installedBuild,
                    null,
                    release,
                    null,
                    Detail(installed, release.Version, installedBuild, release.Build, differs),
                    warnings,
                    differs,
                    patchFailure);
            }

            failures.Add(
                $"The official source offers {release.Version}, not '{requested}'.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            failures.Add("The official Hytale source timed out.");
        }
        catch (Exception exception) when (
            exception is HytaleException or ContentException or HttpRequestException
                or IOException)
        {
            failures.Add(exception.Message);
        }

        foreach (var mirror in stored)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (requested is null)
                {
                    var latestMirror = await installer.ResolveLatestAsync(
                        mirror,
                        install.Patchline,
                        version: null,
                        ct).ConfigureAwait(false);
                    var differs = installedBuild is { } installedNumber
                        && latestMirror.Build is { } availableNumber
                            ? installedNumber < availableNumber
                            : !Same(installed, latestMirror.Version);
                    return new Resolution(
                        "mirror",
                        latestMirror.Version,
                        latestMirror.Build,
                        installedBuild,
                        null,
                        latestMirror,
                        mirror,
                        Detail(
                            installed,
                            latestMirror.Version,
                            installedBuild,
                            latestMirror.Build,
                            differs),
                        warnings,
                        differs,
                        patchFailure);
                }

                var versions = await installer.ListMirrorVersionsAsync(
                    mirror, install.Patchline, ct).ConfigureAwait(false);
                if (!versions.Any(version => Same(version, requested)))
                {
                    failures.Add(
                        $"Mirror '{mirror.Name}' does not list version '{requested}'.");
                    continue;
                }

                var release = await installer.ResolveLatestAsync(
                    mirror,
                    install.Patchline,
                    requested,
                    ct).ConfigureAwait(false);
                return new Resolution(
                    "mirror",
                    release.Version,
                    release.Build,
                    installedBuild,
                    null,
                    release,
                    mirror,
                    Detail(installed, release.Version, installedBuild, release.Build, true),
                    warnings,
                    UpdateAvailable: true,
                    patchFailure);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HytaleException or HttpRequestException or IOException)
            {
                failures.Add($"Mirror '{mirror.Name}': {exception.Message}");
            }
        }

        if (requested is not null)
        {
            var known = latest is null
                ? "no configured source lists it"
                : $"the official source offers build {latest.Build}"
                    + (latest.VersionName is null ? string.Empty : $" ({latest.VersionName})");
            throw new GameUpdateException(
                GameUpdateErrorCodes.VersionUnsupported,
                $"Hytale {install.Patchline} cannot install version '{requested}': {known}. "
                + "Run: rl game versions list --game eco:hytale");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.CheckFailed,
            "Could not check the Hytale client version. "
            + string.Join(" ", failures)
            + " Run: rl hytale install --allow-download to sign in, or configure a mirror with "
            + "rl hytale mirror add.");
    }

    private static string Detail(
        string? installed,
        string available,
        int? installedBuild,
        int? availableBuild,
        bool differs)
    {
        if (installedBuild is { } current && availableBuild is { } target)
        {
            return differs
                ? $"The installed build {current} and the available build {target} are compared "
                    + "by numeric build id."
                : $"The installed build {current} matches the available build {target}.";
        }

        if (installed is not null && !HytaleClientLocation.SameShape(installed, available))
        {
            return $"The installed label '{installed}' and the source version '{available}' use "
                + "different formats; they are compared as exact strings, not by build order.";
        }

        return differs
            ? $"The installed version '{installed ?? "unknown"}' differs from the available "
                + $"version '{available}'."
            : $"The installed version '{installed ?? available}' matches the available version "
                + $"'{available}'.";
    }

    private static string Prefix(string? value, string prefix) =>
        string.IsNullOrWhiteSpace(value) ? prefix : prefix + " " + value;

    private static string Summary(
        HytaleClientInstall install,
        string? installed,
        Resolution resolution,
        bool differs)
    {
        var available = resolution.AvailableVersion ?? "unknown";
        if (resolution.PatchPlan is { } plan)
        {
            return differs
                ? $"Hytale {install.Patchline}: build {plan.FromBuild} -> {plan.TargetBuild} "
                    + $"({plan.Steps.Count} differential patch step(s))."
                : $"Hytale {install.Patchline}: build {plan.TargetBuild} is current.";
        }

        return differs
            ? $"Hytale {install.Patchline}: installed {installed ?? "unknown"}, "
                + $"{resolution.Source} offers {available}."
            : $"Hytale {install.Patchline}: client {installed ?? available} is current for "
                + $"{resolution.Source}.";
    }

    private static int? Numeric(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            && number > 0
            ? number
            : null;

    private static bool Same(string? left, string? right) =>
        left is not null
        && right is not null
        && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private sealed record Resolution(
        string Source,
        string? AvailableVersion,
        int? AvailableBuild,
        int? InstalledBuild,
        HytalePatchPlan? PatchPlan,
        HytaleClientRelease? Release,
        HytaleMirror? Mirror,
        string? Detail,
        IReadOnlyList<string> Warnings,
        bool UpdateAvailable,
        string? PatchFailure);

    private sealed class PatchBytesProgress(IProgress<GameUpdateProgress> progress)
        : IProgress<HytaleInstallProgress>
    {
        public void Report(HytaleInstallProgress value) =>
            progress.Report(new GameUpdateProgress(
                value.Stage,
                (int)Math.Min(value.CompletedBytes, int.MaxValue),
                (int)Math.Min(value.TotalBytes, int.MaxValue),
                value.TotalBytes > 0 ? (double)value.CompletedBytes / value.TotalBytes : null,
                value.CompletedBytes));
    }

    private sealed class InstallProgress(
        IProgress<GameUpdateProgress>? progress,
        List<string> stages,
        object gate) : IProgress<HytaleInstallProgress>
    {
        public void Report(HytaleInstallProgress value)
        {
            lock (gate)
            {
                if (value.Stage is "cached" or "sign-in")
                    stages.Add(value.Stage);
            }

            progress?.Report(new GameUpdateProgress(
                value.Stage,
                (int)Math.Min(value.CompletedBytes, int.MaxValue),
                (int)Math.Min(value.TotalBytes, int.MaxValue),
                value.TotalBytes > 0 ? (double)value.CompletedBytes / value.TotalBytes : null,
                value.CompletedBytes));
        }
    }
}
