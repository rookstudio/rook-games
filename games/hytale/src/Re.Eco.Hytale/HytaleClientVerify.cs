using Re.GameKit;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>Hytale install integrity. With a launcher marker it checks the recorded file baseline;
/// without one it can only check that the client, assets and server jar exist. Repair restores the
/// recorded version from an already cached archive and refuses to move the install to another one.</summary>
public sealed class HytaleClientVerify(
    HytaleGame game,
    HytaleInstaller installer) : IGameVerify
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

        var before = await InspectAsync(install, ct).ConfigureAwait(false);
        if (before.Complete)
        {
            return before with
            {
                Summary = $"Hytale {install.Patchline} client {marker.Version} needs no repair.",
            };
        }

        var archive = installer.FindCachedArchive(
            install.Patchline, marker.Version, marker.Sha256)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.VerifyFailed,
                $"No cached archive for the recorded Hytale {install.Patchline} client "
                + $"{marker.Version}. Repair does not download because it must not move the "
                + $"version. Run: {HytaleClientLocation.UpdateCommand}");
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

    private static async Task<GameVerifyResult> InspectAsync(
        HytaleClientInstall install,
        CancellationToken ct)
    {
        var marker = HytaleClientLocation.Marker(install);
        return marker is null
            ? Presence(install)
            : await BaselineAsync(install, marker, ct).ConfigureAwait(false);
    }

    private static async Task<GameVerifyResult> BaselineAsync(
        HytaleClientInstall install,
        HytaleClientMarker marker,
        CancellationToken ct)
    {
        var findings = new List<GameVerifyFinding>();
        var warnings = new List<string>();
        var checkedFiles = 0;
        foreach (var file in marker.Files)
        {
            ct.ThrowIfCancellationRequested();
            string path;
            try
            {
                path = PathSafety.CombineWithin(install.GameDirectory, file.Path);
            }
            catch (PathSafetyException)
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "unreadable",
                    $"The recorded baseline path '{file.Path}' is not a safe relative path."));
                continue;
            }

            checkedFiles++;
            if (!File.Exists(path))
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "missing", $"{file.Path} is missing.", file.Path));
                continue;
            }

            long length;
            try
            {
                length = new FileInfo(path).Length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "unreadable", $"{file.Path} could not be read: {exception.Message}", file.Path));
                continue;
            }

            if (length != file.Bytes)
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "mismatch",
                    $"{file.Path} is {length} bytes; {file.Bytes} were recorded.",
                    file.Path));
                continue;
            }

            if (!file.Hashed || file.Sha256 is not { Length: > 0 } expected)
                continue;
            string actual;
            try
            {
                actual = await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "unreadable", $"{file.Path} could not be hashed: {exception.Message}",
                    file.Path));
                continue;
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                Add(findings, warnings, new GameVerifyFinding(
                    "mismatch", $"{file.Path} does not match its recorded SHA-256.", file.Path));
            }
        }

        var missing = findings.Count(finding => finding.Kind == "missing");
        return new GameVerifyResult(
            HytaleClientLocation.GameId,
            install.Instance?.Id,
            findings.Count == 0,
            checkedFiles,
            missing,
            0,
            findings.Count == 0
                ? $"Hytale {install.Patchline} client {marker.Version} matches its recorded "
                    + $"{checkedFiles}-file baseline."
                : $"Hytale {install.Patchline} client {marker.Version}: {findings.Count} "
                    + $"issue(s) across {checkedFiles} recorded file(s).")
        {
            Findings = findings,
            Warnings = warnings,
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
