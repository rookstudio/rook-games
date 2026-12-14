using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>SS14's install-integrity capability. The "install" is a multi-version cache, so the
/// adapter verifies every installed engine archive, the engine modules the selected content
/// version pins, and that version's own blobs. Repair re-fetches damaged engines at the exact same
/// version and never follows a manifest redirect to another version; a damaged content version is
/// removed through the existing store repair path for a same-version re-download on the next play.</summary>
internal sealed class SS14VerifyGame(SS14Game game) : IGameVerify
{
    /// <summary>The one instance SS14 exposes: its module-wide cache.</summary>
    internal const string DefaultInstanceId = ContentInstanceIds.Single;

    /// <summary>What <see cref="GameVerifyResult.Checked"/> counts: manifest entries.</summary>
    internal const string CheckedKind = "manifest";

    private const string InstalledModuleMarker = ".installed.json";

    /// <inheritdoc />
    public string GameId => SS14GameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<GameVerifyResult> VerifyAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        EnsureInstance(instanceId);
        var inspection = await InspectAsync(ct).ConfigureAwait(false);
        return inspection.ToResult(instanceId, 0);
    }

    /// <inheritdoc />
    public async Task<GameVerifyResult> RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Repairing the SS14 install writes its files; re-run with confirmation.");
        }

        var before = await InspectAsync(ct).ConfigureAwait(false);
        var warnings = new List<string>(before.Warnings);
        var repairedPaths = new HashSet<string>(StringComparer.Ordinal);
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var damaged in before.DamagedEngines)
        {
            if (!request.AllowDownload)
            {
                warnings.Add(
                    $"Engine {damaged.Version} is damaged and was left untouched; re-run with "
                    + "--allow-download to restore the same version.");
                continue;
            }
            SS14ResolvedEngine resolved;
            try
            {
                resolved = await game.Engines.ResolveAsync(damaged.Version, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add($"Engine {damaged.Version} could not be resolved: {exception.Message}");
                continue;
            }
            if (!string.Equals(resolved.Version, damaged.Version, StringComparison.Ordinal))
            {
                warnings.Add(
                    $"Repair would move engine {damaged.Version} to {resolved.Version}; it was "
                    + "left untouched. Install the other version explicitly.");
                continue;
            }

            // Move the damaged files aside so a failed re-download cannot leave less than it
            // found; the same version is restored on success.
            var record = game.Engines.EngineRecord(damaged.Version);
            var stamp = Guid.NewGuid().ToString("n");
            var parkedArchive = damaged.Path + ".damaged-" + stamp;
            var parkedRecord = record + ".damaged-" + stamp;
            try
            {
                if (File.Exists(damaged.Path))
                    File.Move(damaged.Path, parkedArchive);
                if (File.Exists(record))
                    File.Move(record, parkedRecord);
                await game.Engines.EnsureEngineAsync(
                    damaged.Version,
                    allowDownload: true,
                    progress == null ? null : new ProgressAdapter(progress),
                    ct: ct).ConfigureAwait(false);
                TryDelete(parkedArchive);
                TryDelete(parkedRecord);
                repairedPaths.Add(damaged.Path);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                TryDelete(damaged.Path);
                TryDelete(record);
                if (File.Exists(parkedArchive))
                    File.Move(parkedArchive, damaged.Path, overwrite: true);
                if (File.Exists(parkedRecord))
                    File.Move(parkedRecord, record, overwrite: true);
                warnings.Add($"Engine {damaged.Version} could not be restored: {exception.Message}");
            }
        }

        foreach (var module in before.MissingModules)
        {
            if (!request.AllowDownload)
            {
                warnings.Add(
                    $"Engine module {module.Name} {module.Version} is missing and was left "
                    + "untouched; re-run with --allow-download to restore it.");
                continue;
            }
            SS14ResolvedModule resolved;
            try
            {
                resolved = await game.Engines.ResolveModuleAsync(
                    module.Name, module.EngineVersion, ct: ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add(
                    $"Engine module {module.Name} could not be resolved: {exception.Message}");
                continue;
            }
            if (!string.Equals(resolved.Version, module.Version, StringComparison.Ordinal))
            {
                warnings.Add(
                    $"Repair would move engine module {module.Name} {module.Version} to "
                    + $"{resolved.Version}; it was left untouched.");
                continue;
            }
            try
            {
                await game.Engines.EnsureModulesAsync(
                    module.EngineVersion,
                    [module.Name],
                    allowDownload: true,
                    ct: ct).ConfigureAwait(false);
                repairedPaths.Add(module.Path);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add(
                    $"Engine module {module.Name} could not be restored: {exception.Message}");
            }
        }

        if (before.ContentVersion is { } version && !before.ContentHealthy)
        {
            var repair = await game.Content.RepairAsync(deep: true, ct).ConfigureAwait(false);
            if (repair.Healthy)
            {
                replaced.Add(version.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                warnings.Add(
                    $"Content version {version.ForkId} {version.ForkVersion} was removed; the next "
                    + "play downloads the same server version again.");
            }
            else
            {
                warnings.AddRange(repair.Problems);
            }
        }

        var after = await InspectAsync(ct).ConfigureAwait(false);
        var remaining = after.Findings
            .Select(finding => finding.Path)
            .ToHashSet(StringComparer.Ordinal);
        var findings = new List<GameVerifyFinding>(before.Findings.Count + after.Findings.Count);
        var repaired = 0;
        foreach (var finding in before.Findings)
        {
            var isContent = finding.Path is null
                || (!IsUnder(finding.Path, game.Engines.EnginesRoot)
                    && !IsUnder(finding.Path, game.Engines.ModulesRoot));
            if (isContent)
            {
                findings.Add(finding with
                {
                    Message = replaced.Count > 0
                        ? finding.Message
                            + " The damaged version was removed for re-download."
                        : finding.Message,
                });
                continue;
            }
            if (finding.Path is not null
                && repairedPaths.Contains(finding.Path)
                && !remaining.Contains(finding.Path))
            {
                repaired++;
                findings.Add(finding with { Repaired = true });
            }
            else
            {
                findings.Add(finding);
            }
        }
        foreach (var finding in after.Findings)
        {
            if (!findings.Any(existing => string.Equals(
                    existing.Path, finding.Path, StringComparison.Ordinal)
                && string.Equals(existing.Kind, finding.Kind, StringComparison.Ordinal)))
            {
                findings.Add(finding);
            }
        }

        return new GameVerifyResult(
            GameId,
            Normalize(instanceId: after.InstanceId),
            after.Findings.Count == 0,
            after.Checked,
            after.Missing,
            repaired,
            Summary(after, repaired))
        {
            Findings = findings,
            Warnings = warnings,
            ChecksKind = CheckedKind,
        };
    }

    private async Task<Inspection> InspectAsync(CancellationToken ct)
    {
        var findings = new List<GameVerifyFinding>();
        var warnings = new List<string>();
        var damaged = new List<SS14EngineInstall>();
        var missingModules = new List<MissingModule>();
        var checkedCount = 0;
        var missingCount = 0;

        foreach (var engine in game.Engines.ListInstalled())
        {
            ct.ThrowIfCancellationRequested();
            checkedCount++;
            if (!engine.Present)
            {
                missingCount++;
                damaged.Add(engine);
                findings.Add(new GameVerifyFinding(
                    "missing",
                    $"Robust engine {engine.Version} has a record but its archive is missing.",
                    engine.Path));
                continue;
            }
            if (await game.Engines.VerifyEngineAsync(engine, ct).ConfigureAwait(false))
                continue;
            damaged.Add(engine);
            findings.Add(new GameVerifyFinding(
                "mismatch",
                $"Robust engine {engine.Version} does not match its published SHA-256 or Ed25519 "
                + "signature.",
                engine.Path));
        }

        var versions = File.Exists(game.Content.DatabasePath)
            ? await game.Content.ListVersionsAsync(ct).ConfigureAwait(false)
            : [];
        SS14ContentVersion? selected = versions.FirstOrDefault();
        var contentHealthy = true;
        if (selected is null)
        {
            warnings.Add("No content version is cached; only the engine archives were verified.");
        }
        else
        {
            checkedCount++;
            var (engineVersion, _) = await game.Content.DependenciesAsync(selected.Id, ct)
                .ConfigureAwait(false);
            foreach (var module in await game.Content.ModuleDependenciesAsync(selected.Id, ct)
                         .ConfigureAwait(false))
            {
                checkedCount++;
                var directory = game.Engines.ModuleDirectory(module.Name, module.Version);
                var hasMarker = File.Exists(Path.Combine(directory, InstalledModuleMarker));
                var hasFiles = hasMarker && DirectoryExistsWithFiles(directory);
                if (hasMarker && hasFiles)
                    continue;
                missingCount++;
                missingModules.Add(new MissingModule(
                    module.Name, module.Version, engineVersion, directory));
                findings.Add(new GameVerifyFinding(
                    "missing",
                    $"Engine module {module.Name} {module.Version} is required by content version "
                    + $"{selected.ForkId} {selected.ForkVersion} but its directory is missing or "
                    + "incomplete.",
                    directory));
            }

            var verification = await game.Content.VerifyVersionAsync(
                selected.Id, deep: true, ct).ConfigureAwait(false);
            contentHealthy = verification.Healthy;
            if (!verification.Healthy)
            {
                missingCount += verification.MissingBlobs > 0 || verification.CorruptBlobs > 0
                    ? 1
                    : 0;
                findings.Add(new GameVerifyFinding(
                    verification.MissingBlobs > 0 ? "missing" : "mismatch",
                    $"Content version {selected.ForkId} {selected.ForkVersion} failed verification: "
                    + string.Join("; ", verification.Problems),
                    game.Content.DatabasePath));
            }
        }

        warnings.Add(
            "Engine modules are verified by their install marker and files; the Robust module "
            + "manifest publishes no per-file hashes.");

        return new Inspection(
            findings,
            warnings,
            damaged,
            missingModules,
            selected,
            contentHealthy,
            checkedCount,
            missingCount,
            DefaultInstanceId);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover parked file is harmless; the finding already reports the failure.
        }
    }

    private static bool DirectoryExistsWithFiles(string directory)
    {
        try
        {
            return Directory.Exists(directory)
                && Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsUnder(string path, string root)
    {
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string Summary(Inspection after, int repaired)
    {
        if (after.Findings.Count == 0)
        {
            return repaired > 0
                ? $"Repaired {repaired} item(s); every checked engine, module and content version "
                    + "is present and correct."
                : "Every checked engine, module and content version is present and correct.";
        }
        return $"{after.Findings.Count} install finding(s) remain; the summary names each path.";
    }

    private static void EnsureInstance(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)
            || string.Equals(instanceId, DefaultInstanceId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        throw new GameUpdateException(
            GameUpdateErrorCodes.NoInstance,
            $"SS14 exposes one install, '{DefaultInstanceId}', not '{instanceId}'.");
    }

    private static string? Normalize(string? instanceId) =>
        string.IsNullOrWhiteSpace(instanceId) ? DefaultInstanceId : instanceId;

    private sealed record MissingModule(
        string Name,
        string Version,
        string EngineVersion,
        string Path);

    private sealed record Inspection(
        IReadOnlyList<GameVerifyFinding> Findings,
        IReadOnlyList<string> Warnings,
        IReadOnlyList<SS14EngineInstall> DamagedEngines,
        IReadOnlyList<MissingModule> MissingModules,
        SS14ContentVersion? ContentVersion,
        bool ContentHealthy,
        int Checked,
        int Missing,
        string InstanceId)
    {
        public GameVerifyResult ToResult(string? instanceId, int repaired) =>
            new(
                SS14GameStatus.EcosystemId,
                Normalize(instanceId),
                Findings.Count == 0,
                Checked,
                Missing,
                repaired,
                Summary(this, repaired))
            {
                Findings = this.Findings,
                Warnings = this.Warnings,
                ChecksKind = CheckedKind,
            };
    }

    private sealed class ProgressAdapter(IProgress<GameUpdateProgress> sink)
        : IProgress<SS14Progress>
    {
        public void Report(SS14Progress value) => sink.Report(new GameUpdateProgress(
            value.Stage,
            Done: (int)Math.Min(int.MaxValue, value.Completed),
            Total: (int)Math.Min(int.MaxValue, value.Total ?? 0),
            Fraction: value.Fraction,
            Bytes: value.Completed));
    }
}
