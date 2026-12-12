using Re.GameKit;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>Hytale install integrity. With a launcher marker it checks the recorded file baseline;
/// without one it can only check that the client, assets and server jar exist. Repair restores the
/// recorded version from an already cached archive and refuses to move the install to another one.</summary>
public sealed class HytaleClientVerify(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors? mirrors = null) : IGameVerify
{
    private const int MaxFindings = 512;

    /// <inheritdoc />
    public string GameId => HytaleClientLocation.GameId;

    /// <inheritdoc />
    public async Task<GameVerifyResult> VerifyAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var install = await HytaleClientLocation.FindAsync(game, installer, instanceId, ct)
            .ConfigureAwait(false)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Hytale is not installed. Run: rl hytale install --allow-download");
        return await InspectAsync(install, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Repairing the Hytale install writes its files; re-run with confirmation.");
        }

        if (!request.AllowDownload)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.DownloadNotAllowed,
                "Repairing the Hytale install needs the download grant even when the archive is "
                + "cached; pass --allow-download.");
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
                + "layout, so the launcher will not write to it.");
        }

        var marker = HytaleClientLocation.Marker(install)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                "No launcher marker records this Hytale install's version, so a repair cannot "
                + $"restore an exact build. Run: {HytaleClientLocation.UpdateCommand}");
        if (marker.PendingBuild is { } pending)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"Hytale build {marker.Build?.ToString() ?? "unknown"} has an interrupted update "
                + $"to build {pending}; repair would restore the old build over a partially "
                + "patched tree. Run: " + HytaleClientLocation.UpdateCommand + " to resume.");
        }

        var before = await InspectAsync(install, ct).ConfigureAwait(false);
        if (before.Complete)
        {
            return before with
            {
                Summary = $"Hytale {install.Patchline} client {marker.Version} needs no repair.",
            };
        }

        // A marker written by a differential update has no archive digest. A cache entry named
        // after the display version cannot prove it is that build, so resolve the exact build
        // from a source instead of restoring a stale full archive.
        var archive = marker.Sha256 is { Length: > 0 }
            ? installer.FindCachedArchive(install.Patchline, marker.Version, marker.Sha256)
            : null;
        archive ??= await DownloadRecordedAsync(install, marker, progress, ct)
            .ConfigureAwait(false);
        if (marker.Sha256 is { Length: > 0 } expected)
        {
            string? actual;
            try
            {
                actual = await AtomicFile.Sha256Async(archive, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.VerifyFailed,
                    $"The cached Hytale archive '{archive}' is unreadable; repair will not guess "
                    + $"another build. Run: {HytaleClientLocation.UpdateCommand}");
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new GameUpdateException(
                    GameUpdateErrorCodes.VerifyFailed,
                    $"The cached archive '{archive}' does not match the recorded digest for "
                    + $"{marker.Version}; repair will not move the version. Run: "
                    + HytaleClientLocation.UpdateCommand);
            }
        }

        HytaleInstallResult restored;
        try
        {
            restored = await installer.InstallAsync(
                new HytaleInstallRequest(install.Patchline, ArchivePath: archive, Force: true),
                progress: new InstallProgress(progress),
                ct: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            throw new GameUpdateException(GameUpdateErrorCodes.VerifyFailed, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"The cached Hytale archive could not be restored: {exception.Message}");
        }

        var baseline = await HytaleClientMarker.BaselineAsync(restored.GameDirectory, ct)
            .ConfigureAwait(false);
        await HytaleClientMarker.WriteAsync(
            HytaleClientMarker.PathFor(restored.GameDirectory),
            marker with { Files = baseline },
            ct).ConfigureAwait(false);

        var after = await InspectAsync(install, ct).ConfigureAwait(false);
        var remaining = after.Findings
            .Where(finding => finding.Path is not null)
            .Select(finding => finding.Path!)
            .ToHashSet(StringComparer.Ordinal);
        var findings = before.Findings
            .Select(finding => finding with
            {
                Repaired = finding.Path is not null && !remaining.Contains(finding.Path),
            })
            .ToArray();
        var repaired = findings.Count(finding => finding.Repaired);
        return new GameVerifyResult(
            GameId,
            request.InstanceId ?? install.Instance?.Id,
            after.Complete,
            after.Checked,
            after.Missing,
            repaired,
            after.Complete
                ? $"Restored {repaired} file(s) from the cached Hytale {install.Patchline} client "
                    + $"{marker.Version}."
                : $"Restored {repaired} file(s); {after.Missing} still missing for Hytale "
                    + $"{install.Patchline} client {marker.Version}.")
        {
            Findings = findings,
            Warnings =
            [
                .. after.Warnings,
                $"Repair restored the recorded version {marker.Version}; it never moves the "
                    + "install to another build.",
            ],
        };
    }

    /// <summary>Downloads the recorded build when no cached archive exists, but only when the
    /// configured sources still offer exactly that version. A newer build is never substituted:
    /// repair restores a version, an update moves it.</summary>
    private async Task<string> DownloadRecordedAsync(
        HytaleClientInstall install,
        HytaleClientMarker marker,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        HytaleClientRelease? latest = null;
        try
        {
            latest = await installer.ResolveLatestAsync(install.Patchline, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HytaleException or HttpRequestException or IOException)
        {
            // No signed-in official source; the stored mirrors are tried below.
        }

        var storedMirrors = mirrors is null
            ? []
            : await mirrors.ListAsync(ct).ConfigureAwait(false);
        foreach (var mirror in storedMirrors)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                latest = await installer.ResolveLatestAsync(
                    mirror,
                    install.Patchline,
                    version: marker.Build?.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    ct).ConfigureAwait(false);
                break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HytaleException or HttpRequestException or IOException)
            {
                // Try the next mirror; the refusal below carries the version evidence.
            }
        }

        if (latest is null)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"No cached archive for the recorded Hytale {install.Patchline} client "
                + $"{marker.Version}, and no configured source can serve a build. Repair does not "
                + "download in that case because it must not move the version. Run: "
                + $"{HytaleClientLocation.UpdateCommand}");
        }

        var sameVersion = latest.Build is { } offeredBuildNow
            && marker.Build is { } recordedBuildNow
                ? offeredBuildNow == recordedBuildNow
                : string.Equals(latest.Version, marker.Version, StringComparison.OrdinalIgnoreCase);
        if (!sameVersion)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"The Hytale {install.Patchline} client records {marker.Version}, but the "
                + $"{latest.Source} source now offers {latest.Version}; repair must not move the "
                + "version. Run: rl game update apply --game eco:hytale --install-version "
                + $"{latest.Version} --yes --allow-download");
        }

        if (marker.Build is { } recordedBuild
            && latest.Build is not { } offeredBuild)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"The Hytale {install.Patchline} client records build {recordedBuild}, but the "
                + $"{latest.Source} source publishes no numeric build; repair cannot prove the "
                + "archive is the same build. Run: "
                + HytaleClientLocation.UpdateCommand);
        }

        if (marker.Build is { } currentBuild
            && latest.Build is { } availableBuild
            && currentBuild != availableBuild)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"The Hytale {install.Patchline} client records build {currentBuild}, but the "
                + $"{latest.Source} source offers build {availableBuild}; repair must not move the "
                + "build. Run: rl game update apply --game eco:hytale --install-version "
                + $"{availableBuild} --yes --allow-download");
        }

        if (marker.Sha256 is { Length: > 0 } recorded
            && latest.Sha256 is { Length: > 0 } offered
            && !string.Equals(recorded, offered, StringComparison.OrdinalIgnoreCase))
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"The {latest.Source} source serves Hytale {latest.Version} with a digest that "
                + "does not match the recorded build; repair will not guess another build. Run: "
                + HytaleClientLocation.UpdateCommand);
        }

        try
        {
            return await installer.DownloadReleaseAsync(latest, progress: new InstallProgress(progress), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"Could not download the recorded Hytale {install.Patchline} client "
                + $"{marker.Version}: {exception.Message} Run: {HytaleClientLocation.UpdateCommand}");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"Could not download the recorded Hytale {install.Patchline} client "
                + $"{marker.Version}: {exception.Message} Run: {HytaleClientLocation.UpdateCommand}");
        }
    }

    private static async Task<GameVerifyResult> InspectAsync(
        HytaleClientInstall install,
        CancellationToken ct)
    {
        var marker = HytaleClientLocation.Marker(install);
        if (marker?.PendingBuild is { } pending)
        {
            return new GameVerifyResult(
                HytaleClientLocation.GameId,
                install.Instance?.Id,
                Complete: false,
                Checked: 0,
                Missing: 0,
                Repaired: 0,
                $"Hytale {install.Patchline} build "
                    + $"{marker.Build?.ToString() ?? "unknown"} has an interrupted update to "
                    + $"build {pending}; the file baseline is not meaningful until it resumes.")
            {
                ChecksKind = "update-pending",
                Warnings =
                [
                    "Run " + HytaleClientLocation.UpdateCommand + " to resume the update from "
                        + "the last recorded build.",
                ],
            };
        }

        return marker is null
            ? Presence(install)
            : await BaselineAsync(install, marker, ct).ConfigureAwait(false);
    }

    private static async Task<GameVerifyResult> BaselineAsync(
        HytaleClientInstall install,
        HytaleClientMarker marker,
        CancellationToken ct)
    {
        var comparison = await FileBaseline.CompareAsync(
            install.GameDirectory,
            [.. marker.Files.Select(file => new BaselineFile(
                file.Path,
                file.Bytes,
                file.Sha256,
                file.Hashed))],
            ct).ConfigureAwait(false);

        var findings = new List<GameVerifyFinding>();
        var warnings = new List<string>();
        foreach (var finding in comparison.Findings)
        {
            Add(findings, warnings, new GameVerifyFinding(
                finding.Kind,
                finding.Message,
                finding.Path));
        }

        var checkedFiles = comparison.Checked;
        return new GameVerifyResult(
            HytaleClientLocation.GameId,
            install.Instance?.Id,
            comparison.Complete,
            checkedFiles,
            comparison.Missing,
            0,
            comparison.Complete
                ? $"Hytale {install.Patchline} client {marker.Version} matches its recorded "
                    + $"{checkedFiles}-file baseline."
                : $"Hytale {install.Patchline} client {marker.Version}: {comparison.Findings.Count} "
                    + $"issue(s) across {checkedFiles} recorded file(s).")
        {
            Findings = findings,
            Warnings = warnings,
            ChecksKind = "files",
        };
    }

    private static GameVerifyResult Presence(HytaleClientInstall install)
    {
        var findings = new List<GameVerifyFinding>();
        var root = install.GameDirectory;
        if (!File.Exists(HytaleLayout.ClientExecutable(root)))
        {
            findings.Add(new GameVerifyFinding(
                "missing", "The Hytale client executable is missing."));
        }

        var assetsDirectory = HytaleLayout.AssetsDirectory(root);
        var assetsArchive = HytaleLayout.AssetsArchive(root);
        var hasAssets = File.Exists(assetsArchive)
            || (Directory.Exists(assetsDirectory) && HasAnyFile(assetsDirectory));
        if (!hasAssets)
        {
            findings.Add(new GameVerifyFinding(
                "missing", "The Hytale client has neither Client/Assets nor Assets.zip."));
        }

        var server = Path.Combine(root, "Server", "HytaleServer.jar");
        if (!File.Exists(server))
        {
            findings.Add(new GameVerifyFinding(
                "missing",
                "Server/HytaleServer.jar is missing.",
                "Server/HytaleServer.jar"));
        }

        return new GameVerifyResult(
            HytaleClientLocation.GameId,
            install.Instance?.Id,
            findings.Count == 0,
            3,
            findings.Count,
            0,
            findings.Count == 0
                ? "Every presence check for the Hytale client passed; no file baseline is "
                    + "recorded."
                : $"Hytale {install.Patchline} client is incomplete: {findings.Count} of 3 "
                    + "presence checks failed.")
        {
            Findings = findings,
            ChecksKind = "presence",
            Warnings =
            [
                "No launcher marker records this install's file baseline; verification is "
                    + "presence-only (client, assets, server jar) and cannot detect a corrupted "
                    + "or changed file.",
            ],
        };
    }

    private static bool HasAnyFile(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Add(
        List<GameVerifyFinding> findings,
        List<string> warnings,
        GameVerifyFinding finding)
    {
        if (findings.Count < MaxFindings)
        {
            findings.Add(finding);
            return;
        }

        if (warnings.Count == 0
            || !warnings[^1].StartsWith("More than", StringComparison.Ordinal))
        {
            warnings.Add(
                $"More than {MaxFindings} issues were found; the list is truncated.");
        }
    }

    private sealed class InstallProgress(IProgress<GameUpdateProgress>? progress)
        : IProgress<HytaleInstallProgress>
    {
        public void Report(HytaleInstallProgress value) =>
            progress?.Report(new GameUpdateProgress(
                value.Stage,
                (int)Math.Min(value.CompletedBytes, int.MaxValue),
                (int)Math.Min(value.TotalBytes, int.MaxValue),
                value.TotalBytes > 0 ? (double)value.CompletedBytes / value.TotalBytes : null,
                value.CompletedBytes));
    }
}
