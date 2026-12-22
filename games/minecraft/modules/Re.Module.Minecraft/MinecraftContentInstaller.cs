using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>The archive target set Minecraft accepts from a person's own zip: only the folders the
/// game scans for loadable content. A mapping cannot name another folder and cannot escape the
/// instance root.</summary>
internal static class MinecraftContentInstallLayout
{
    internal const string InstanceRoot = "instance";

    internal static readonly string[] Roots = ["mods", "resourcepacks", "shaderpacks"];

    internal static bool IsInstallRoot(string targetPrefix)
    {
        if (targetPrefix.Length == 0)
            return false;
        var slash = targetPrefix.IndexOf('/');
        var head = slash < 0 ? targetPrefix : targetPrefix[..slash];
        return Roots.Contains(head, StringComparer.Ordinal);
    }
}

/// <summary>The deployment seam an archive install uses. The installer owns archive interpretation;
/// the deployment adapter merges the approved files into the instance's complete desired state so a
/// pack or mod generation is never treated as removed by an installer apply.</summary>
internal interface IMinecraftArchiveDeployment
{
    Task<ContentDeploymentResult> ApplyArchiveAsync(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> files,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct);
}

/// <summary>Installs one local zip below <c>mods/</c>, <c>resourcepacks/</c> or
/// <c>shaderpacks/</c> through explicit mappings. The plan is read-only and hash-pinned; an apply
/// refuses without consent or when the archive no longer reproduces the reviewed plan. The
/// extracted files are handed to the deployment engine as adopted external bytes, so the pack and
/// mod desired states never own or retire them.</summary>
internal sealed class MinecraftContentInstaller(
    Func<IStore> store,
    IMinecraftArchiveDeployment deployment,
    string stagingDirectory,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IContentInstaller
{
    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stagingDirectory)) ?? ".", "tmp")
        : Path.GetFullPath(scratchDirectory);
    private const string InstanceRoot = MinecraftContentInstallLayout.InstanceRoot;

    private static readonly JsonSerializerOptions CanonicalJson =
        new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <inheritdoc />
    public string GameId => MinecraftPlugin.EcosystemId;

    /// <inheritdoc />
    public async Task<ContentArchiveInstallPlan> PlanAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(choices);
        var source = ValidateArchivePath(archivePath);
        using var staged = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var plan = await PlanCoreAsync(
            instanceId, staged.Path, mappings, choices, ct).ConfigureAwait(false);
        return plan with { ArchivePath = source };
    }

    private static string ValidateArchivePath(string archivePath)
    {
        var archive = Path.GetFullPath(archivePath);
        if (!File.Exists(archive))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' does not exist.");
        }
        if (!string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.UnsupportedFormat,
                "Only a .zip archive can be installed into Minecraft. Extract another format first.");
        }
        return archive;
    }

    private async Task<ContentArchiveInstallPlan> PlanCoreAsync(
        string instanceId,
        string archivePath,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct)
    {
        await ResolveAsync(instanceId, ct).ConfigureAwait(false);

        var archive = Path.GetFullPath(archivePath);

        string archiveSha;
        try
        {
            archiveSha = await AtomicFile.Sha256Async(archive, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' cannot be read: {exception.Message}");
        }

        IReadOnlyList<ArchiveEntryInfo> entries;
        try
        {
            entries = await Archives.ListAsync(archive, ct: ct).ConfigureAwait(false);
        }
        catch (ArchiveUnsupportedException exception)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.UnsupportedFormat, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException or UnauthorizedAccessException or ArchiveLimitException)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.SourceMissing,
                $"The archive '{archive}' cannot be read: {exception.Message}");
        }

        var conflicts = new List<ContentFileConflict>();
        var warnings = new List<string>();
        var normalized = NormalizeMappings(mappings, choices, conflicts, warnings);
        var files = new List<ContentArchiveFile>();
        var seen = new Dictionary<string, ContentArchiveFile>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.IsDirectory)
                continue;
            var mapping = Match(normalized, entry.Path);
            if (mapping is null)
                continue;
            var relative = Strip(entry.Path, mapping.ArchivePrefix);
            if (relative is null)
                continue;
            var targetRelative = string.IsNullOrEmpty(mapping.TargetPrefix)
                ? relative
                : mapping.TargetPrefix + "/" + relative;
            if (!PathSafety.TryRelative(targetRelative, out var safe)
                || !string.Equals(safe, targetRelative, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(mapping.RootId, targetRelative),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    $"The archive entry '{entry.Path}' does not map to a confined target."));
                continue;
            }

            var file = new ContentArchiveFile(
                entry.Path,
                new ContentFileTarget(mapping.RootId, safe),
                entry.Length);
            var key = mapping.RootId + "\u0000" + safe;
            if (seen.TryGetValue(key, out var duplicate))
            {
                conflicts.Add(new ContentFileConflict(
                    file.Target,
                    [duplicate.ArchivePath, file.ArchivePath],
                    ContentInstallErrorCodes.DuplicateTarget,
                    $"Both '{duplicate.ArchivePath}' and '{file.ArchivePath}' map to '{safe}'."));
                continue;
            }
            seen[key] = file;
            files.Add(file);
        }

        CheckFileVsFolder(files, conflicts);
        if (files.Count == 0 && conflicts.Count == 0)
        {
            conflicts.Add(new ContentFileConflict(
                new ContentFileTarget(InstanceRoot, string.Empty),
                [],
                ContentInstallErrorCodes.Empty,
                "The mappings selected no file from this archive."));
        }

        var ordered = files
            .OrderBy(file => file.Target.RootId, StringComparer.Ordinal)
            .ThenBy(file => file.Target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var choiceMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (choices.Values is not null)
        {
            foreach (var (key, value) in choices.Values)
                choiceMap[key] = value;
        }
        var planHash = Hash(GameId, instanceId, archiveSha, ordered, normalized, choiceMap);
        return new ContentArchiveInstallPlan(
            GameId,
            instanceId,
            archive,
            archiveSha,
            planHash,
            conflicts.Count == 0,
            ordered,
            conflicts,
            warnings,
            choiceMap);
    }

    /// <inheritdoc />
    public async Task<ContentArchiveInstallResult> ApplyAsync(
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.ConsentRequired,
                "The caller did not confirm the archive install.");
        }
        if (!string.Equals(request.GameId, GameId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The request names a different installer game.");
        }

        var requestedArchive = ValidateArchivePath(request.ArchivePath);
        using var stagedArchive = await MinecraftStagedInput.StageAsync(
            requestedArchive, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var plan = await PlanCoreAsync(
                request.InstanceId,
                stagedArchive.Path,
                request.Mappings,
                request.Choices,
                ct)
            .ConfigureAwait(false);
        if (request.ExpectedPlanHash is { Length: > 0 } expected
            && !string.Equals(expected, plan.PlanHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PlanMismatch,
                "The archive plan no longer matches the approved hash.");
        }
        if (!plan.CanApply)
        {
            var first = plan.Conflicts[0];
            throw new ContentCapabilityException(first.Kind, first.Message);
        }

        var stagingRoot = Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(
            stagingRoot,
            "install-" + plan.PlanHash[..16] + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        if (new DirectoryInfo(staging).LinkTarget is not null
            || (File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0)
        {
            throw new ContentCapabilityException(
                ContentInstallErrorCodes.PathEscape,
                $"The staging directory '{staging}' is a symbolic link or reparse point.");
        }
        try
        {
            try
            {
                await Archives.ExtractAsync(plan.ArchivePath, staging, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (ArchiveUnsupportedException exception)
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.UnsupportedFormat, exception.Message);
            }

            var desired = new List<ContentDeploymentFile>(plan.Files.Count);
            foreach (var file in plan.Files)
            {
                ct.ThrowIfCancellationRequested();
                string source;
                try
                {
                    source = PathSafety.CombineWithin(staging, file.ArchivePath);
                }
                catch (PathSafetyException exception)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.PathEscape, exception.Message);
                }
                if (!File.Exists(source) || new FileInfo(source).LinkTarget is not null)
                {
                    throw new ContentCapabilityException(
                        ContentInstallErrorCodes.SourceMissing,
                        $"The archive entry '{file.ArchivePath}' did not extract to a regular file.");
                }
                var size = new FileInfo(source).Length;
                var sha = await AtomicFile.Sha256Async(source, ct).ConfigureAwait(false);
                desired.Add(new ContentDeploymentFile(
                    "install:" + plan.ArchiveSha256 + ":" + file.Target.RootId + "/"
                        + file.Target.RelativePath,
                    file.Target,
                    source,
                    sha,
                    size,
                    ContentDeploymentOrigins.External));
            }

            var applied = await deployment.ApplyArchiveAsync(
                    request.InstanceId, desired, progress, ct)
                .ConfigureAwait(false);
            return new ContentArchiveInstallResult(
                GameId,
                request.InstanceId,
                plan.PlanHash,
                desired.Count,
                applied,
                plan.Warnings);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A staging directory is rebuildable; a failed cleanup must not turn a committed
                // install into a failure.
            }
        }
    }

    private async Task<MinecraftInstance> ResolveAsync(string instanceId, CancellationToken ct)
    {
        var instance = await new MinecraftInstanceRegistry(store()).GetAsync(instanceId, ct)
            .ConfigureAwait(false);
        return instance
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No Minecraft instance matches '{instanceId}'.");
    }

    private static List<NormalizedMapping> NormalizeMappings(
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        List<ContentFileConflict> conflicts,
        List<string> warnings)
    {
        var normalized = new List<NormalizedMapping>(mappings.Count);
        foreach (var mapping in mappings)
        {
            var rootId = string.IsNullOrWhiteSpace(mapping.RootId)
                ? InstanceRoot
                : mapping.RootId.Trim();
            // The contract's default root id is "root"; Minecraft's single deployment root is
            // "instance". Treat the default as the same root rather than refusing a caller that
            // omitted the id.
            if (string.Equals(rootId, "root", StringComparison.Ordinal))
                rootId = InstanceRoot;
            if (!TryPrefix(mapping.ArchivePrefix, out var archivePrefix)
                || !TryPrefix(mapping.TargetPrefix, out var targetPrefix))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(rootId, mapping.TargetPrefix),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    "An archive or target mapping prefix is not a confined relative path."));
                continue;
            }
            if (!string.Equals(rootId, InstanceRoot, StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(rootId, targetPrefix),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    $"Minecraft has one deployment root, '{InstanceRoot}'; '{rootId}' is not it."));
                continue;
            }
            if (!MinecraftContentInstallLayout.IsInstallRoot(targetPrefix))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget(rootId, targetPrefix),
                    [],
                    ContentInstallErrorCodes.PathEscape,
                    "An archive target must be below "
                    + string.Join(", ", MinecraftContentInstallLayout.Roots) + "."));
                continue;
            }
            if (mapping.ChoiceKey is { Length: > 0 } key)
            {
                var selected = choices.Get(key);
                if (selected is null
                    || (mapping.ChoiceValue is { Length: > 0 } value
                        && !string.Equals(selected, value, StringComparison.Ordinal)))
                {
                    conflicts.Add(new ContentFileConflict(
                        new ContentFileTarget(rootId, targetPrefix),
                        [],
                        ContentInstallErrorCodes.ChoiceRequired,
                        $"The mapping requires choice '{key}'"
                        + (mapping.ChoiceValue is { Length: > 0 }
                            ? $" to be '{mapping.ChoiceValue}'."
                            : ".")));
                    continue;
                }
            }
            normalized.Add(new NormalizedMapping(archivePrefix, targetPrefix, rootId));
        }
        if (normalized.Count == 0 && conflicts.Count == 0)
            warnings.Add("No mapping selected an archive prefix.");
        return normalized;
    }

    private static bool TryPrefix(string value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = string.Empty;
            return true;
        }
        var trimmed = value.Trim().Trim('/').Replace('\\', '/');
        if (trimmed.Length == 0)
        {
            normalized = string.Empty;
            return true;
        }
        if (!PathSafety.TryRelative(trimmed, out normalized))
            return false;
        return true;
    }

    private static NormalizedMapping? Match(
        IReadOnlyList<NormalizedMapping> mappings,
        string path)
    {
        NormalizedMapping? best = null;
        foreach (var mapping in mappings)
        {
            if (!IsBelow(path, mapping.ArchivePrefix))
                continue;
            if (best is null || mapping.ArchivePrefix.Length > best.ArchivePrefix.Length)
                best = mapping;
        }
        return best;
    }

    private static bool IsBelow(string path, string prefix) =>
        prefix.Length == 0
        || path.Equals(prefix, StringComparison.Ordinal)
        || path.StartsWith(prefix + "/", StringComparison.Ordinal);

    private static string? Strip(string path, string prefix)
    {
        if (prefix.Length == 0)
            return path;
        if (path.Equals(prefix, StringComparison.Ordinal))
            return string.Empty;
        return path.StartsWith(prefix + "/", StringComparison.Ordinal)
            ? path[(prefix.Length + 1)..]
            : null;
    }

    private static void CheckFileVsFolder(
        IReadOnlyList<ContentArchiveFile> files,
        List<ContentFileConflict> conflicts)
    {
        var targets = files
            .Select(file => file.Target)
            .OrderBy(target => target.RootId, StringComparer.Ordinal)
            .ThenBy(target => target.RelativePath, StringComparer.Ordinal)
            .ToArray();
        for (var index = 1; index < targets.Length; index++)
        {
            var previous = targets[index - 1];
            var current = targets[index];
            if (string.Equals(previous.RootId, current.RootId, StringComparison.Ordinal)
                && current.RelativePath.StartsWith(
                    previous.RelativePath + "/", StringComparison.Ordinal))
            {
                conflicts.Add(new ContentFileConflict(
                    current,
                    [],
                    ContentInstallErrorCodes.FileVsFolder,
                    $"'{previous.RelativePath}' is both a file and a parent folder."));
            }
        }
    }

    private static string Hash(
        string gameId,
        string instanceId,
        string archiveSha,
        IReadOnlyList<ContentArchiveFile> files,
        IReadOnlyList<NormalizedMapping> mappings,
        IReadOnlyDictionary<string, string> choices)
    {
        var document = new
        {
            gameId,
            instanceId,
            archiveSha,
            files = files.Select(file => new
            {
                path = file.ArchivePath,
                rootId = file.Target.RootId,
                target = file.Target.RelativePath,
                size = file.Size,
            }),
            mappings = mappings.Select(mapping => new
            {
                archive = mapping.ArchivePrefix,
                target = mapping.TargetPrefix,
                rootId = mapping.RootId,
            }),
            choices,
        };
        return Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(document, CanonicalJson))));
    }

    private sealed record NormalizedMapping(
        string ArchivePrefix,
        string TargetPrefix,
        string RootId);
}
