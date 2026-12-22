using System.Diagnostics;
using System.Text.Json;
using Re.Abi;
using Re.GameKit;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace Re.Eco.Drg;

/// <summary>Builds the single <c>mods_P.pak</c> the game mounts and installs it atomically. First
/// mod wins a path conflict, the base game's patched assets always win over a mod copy, mod asset
/// registries are merged into the game registry, and provider-supplied assets are added last when
/// a provider is present.</summary>
public sealed class DrgIntegrator
{
    /// <summary>The integration version written into the marker.</summary>
    public const string IntegrationVersion = "1.0.0";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly DrgLayout _layout;
    private readonly Func<bool> _isGameRunning;
    private readonly Func<string?>? _baseVersion;
    private readonly IProgress<DrgBuildProgress>? _progress;
    private readonly IDrgIntegrationSource? _source;
    private readonly IDrgPakCodec? _codec;
    private DrgIntegrationSnapshot _snapshot = DrgIntegrationSnapshot.NoProvider;

    /// <summary>Creates the integrator over one layout. The optional <paramref name="source"/>
    /// resolves the contract point fresh through the plugin broker, so a separately installed
    /// provider may supply its plan without the official module depending on it. The optional
    /// <paramref name="codec"/> is the bounded pak codec seam; absent, pak operations fail closed
    /// with <c>drg.codec-unavailable</c>.</summary>
    public DrgIntegrator(
        DrgLayout layout,
        Func<bool>? isGameRunning = null,
        Func<string?>? baseVersion = null,
        IProgress<DrgBuildProgress>? progress = null,
        IDrgIntegrationSource? source = null,
        IDrgPakCodec? codec = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
        _baseVersion = baseVersion;
        _progress = progress;
        _source = source;
        _codec = codec;
    }

    /// <summary>The pak codec seam shared with the audit and library surfaces.</summary>
    internal IDrgPakCodec? Codec => _codec;

    /// <summary>Refreshes the cached provider snapshot for one operation. A provider failure is
    /// recorded as a misconfigured snapshot so write paths fail closed instead of falling back to
    /// a plain pak.</summary>
    public async ValueTask RefreshProviderAsync(CancellationToken ct = default)
    {
        if (_source is null)
        {
            _snapshot = DrgIntegrationSnapshot.NoProvider;
            return;
        }
        try
        {
            var snapshot = await _source.SnapshotAsync(ct).ConfigureAwait(false);
            _snapshot = snapshot
                ?? new DrgIntegrationSnapshot(
                    ExtensionPointStatus.Misconfigured,
                    null,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    "The DRG integration provider failed to supply its plan: the snapshot was null.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _snapshot = new DrgIntegrationSnapshot(
                ExtensionPointStatus.Misconfigured,
                null,
                string.Empty,
                string.Empty,
                string.Empty,
                "The DRG integration provider failed to supply its plan: " + exception.Message);
        }
    }

    /// <summary>The cached snapshot for synchronous state inspection.</summary>
    internal DrgIntegrationSnapshot Snapshot() => _snapshot;

    /// <summary>The point-level status; ready when unwired or no provider is installed.</summary>
    public ExtensionPointStatus ProviderStatus => _snapshot.Status;

    /// <summary>True when a provider supplied an integration plan.</summary>
    internal bool HasProvider => _snapshot.HasProvider;

    /// <summary>Refuses a write when the provider point is conflicted, denied, misconfigured or
    /// throwing. Absence stays valid: the official module builds a plain pak.</summary>
    internal DrgIntegrationSnapshot EnsureProviderUsable()
    {
        var snapshot = _snapshot;
        if (snapshot.Refusal is { } refusal)
        {
            throw new DrgIntegrationException(
                DrgIntegrationPoint.Code(snapshot.Status), refusal);
        }
        return snapshot;
    }

    /// <summary>Refreshes the point and plans a runtime-file write from its descriptor and
    /// bounded export without touching the game directory.</summary>
    internal async ValueTask<DrgRuntimeFilePlan?> PlanRuntimeFileAsync(
        bool force,
        CancellationToken ct = default)
    {
        await RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = EnsureProviderUsable();
        return await PlanRuntimeFileCoreAsync(snapshot, force, ct).ConfigureAwait(false);
    }

    private async ValueTask<DrgRuntimeFilePlan?> PlanRuntimeFileCoreAsync(
        DrgIntegrationSnapshot snapshot,
        bool force,
        CancellationToken ct)
    {
        var descriptor = snapshot.Descriptor;
        if (descriptor is null || !descriptor.HasRuntime)
            return null;
        var name = RuntimeFileName(descriptor);
        var path = _layout.RuntimeFile
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        if (File.Exists(path))
        {
            if (RuntimeMatches(descriptor, path))
                return new DrgRuntimeFilePlan(path, false, false, null);
            if (!force)
            {
                throw new InvalidOperationException(
                    "A different runtime file is already installed at "
                    + $"'{path}'. Pass --force to replace it.");
            }
            var source = await MaterializeDescriptorRuntimeAsync(snapshot, descriptor, name, ct)
                .ConfigureAwait(false);
            return new DrgRuntimeFilePlan(path, true, true, source);
        }
        var installSource = await MaterializeDescriptorRuntimeAsync(snapshot, descriptor, name, ct)
            .ConfigureAwait(false);
        return new DrgRuntimeFilePlan(path, true, false, installSource);
    }

    private DrgRuntimeFileRemoval PlanRemoveRuntimeFile(DrgIntegrationDescriptor? descriptor)
    {
        var path = _layout.RuntimeFile;
        if (path is null || !File.Exists(path))
            return new DrgRuntimeFileRemoval(null, false, false);
        return descriptor is not null && RuntimeMatches(descriptor, path)
            ? new DrgRuntimeFileRemoval(path, true, false)
            : new DrgRuntimeFileRemoval(path, false, true);
    }

    /// <summary>Materializes and verifies the descriptor runtime file into the launcher cache and
    /// returns its path, or null when the provider declares no runtime file.</summary>
    internal async Task<string?> MaterializeRuntimeFileAsync(CancellationToken ct = default)
    {
        await RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = EnsureProviderUsable();
        var descriptor = snapshot.Descriptor;
        if (descriptor is null || !descriptor.HasRuntime)
            return null;
        var name = RuntimeFileName(descriptor);
        return await MaterializeDescriptorRuntimeAsync(snapshot, descriptor, name, ct)
            .ConfigureAwait(false);
    }

    private async Task<string> MaterializeDescriptorRuntimeAsync(
        DrgIntegrationSnapshot snapshot,
        DrgIntegrationDescriptor descriptor,
        string runtimeFileName,
        CancellationToken ct)
    {
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache/runtime");
        var cachePath = Path.Combine(_layout.CacheRoot, "runtime", runtimeFileName);
        if (RuntimeMatches(descriptor, cachePath))
            return cachePath;
        using var exported = await ExportProviderAsync(snapshot, descriptor, ct)
            .ConfigureAwait(false);
        if (exported.RuntimePath is not { } exportedRuntime)
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The DRG integration provider exported no runtime file.");
        }
        DrgConfinement.CopyFile(
            _layout.LauncherRoot,
            "cache/runtime/" + runtimeFileName,
            exportedRuntime,
            replace: true);
        if (!RuntimeMatches(descriptor, cachePath))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported runtime file does not match the provider descriptor.");
        }
        return cachePath;
    }

    private sealed class DrgProviderExportLease(
        string launcherRoot,
        string scratchRelative,
        string? runtimePath,
        IReadOnlyList<(string Path, byte[] Bytes)> files) : IDisposable
    {
        public string? RuntimePath { get; } = runtimePath;

        public IReadOnlyList<(string Path, byte[] Bytes)> Files { get; } = files;

        public void Dispose() =>
            DrgConfinement.TryDeleteDirectory(launcherRoot, scratchRelative);
    }

    private async Task<DrgProviderExportLease> ExportProviderAsync(
        DrgIntegrationSnapshot snapshot,
        DrgIntegrationDescriptor descriptor,
        CancellationToken ct)
    {
        if (_source is not { } source)
        {
            throw new DrgIntegrationException(
                "drg.provider-unavailable",
                "The DRG integration point has no provider.");
        }
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var relative = "cache/provider-export-" + Guid.NewGuid().ToString("n");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, relative);
        var target = Path.Combine(_layout.LauncherRoot, relative);
        try
        {
            var export = await source.ExportAsync(target, ct).ConfigureAwait(false);
            var runtimePath = ValidateExportRuntime(descriptor, target, export);
            var files = ReadExportFiles(target, export.FilesRoot, descriptor);
            return new DrgProviderExportLease(
                _layout.LauncherRoot, relative, runtimePath, files);
        }
        catch
        {
            DrgConfinement.TryDeleteDirectory(_layout.LauncherRoot, relative);
            throw;
        }
    }

    private static string? ValidateExportRuntime(
        DrgIntegrationDescriptor descriptor,
        string targetDirectory,
        DrgIntegrationExport export)
    {
        var target = Path.GetFullPath(targetDirectory);
        var runtimePath = export.RuntimePath;
        if (!descriptor.HasRuntime)
        {
            if (!string.IsNullOrEmpty(runtimePath))
            {
                throw new DrgIntegrationException(
                    "drg.export-invalid",
                    "The DRG integration provider exported an undeclared runtime file.");
            }
            return null;
        }
        if (string.IsNullOrWhiteSpace(runtimePath))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The DRG integration provider exported no runtime file.");
        }
        var full = RequireContainedPath(target, runtimePath, "runtime file");
        if (!File.Exists(full))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported runtime file is missing.");
        }
        if (IsLink(full))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported runtime file is a symbolic link.");
        }
        var length = new FileInfo(full).Length;
        if (length <= 0 || length > DrgIntegrationJson.MaxRuntimeBytes
            || length != descriptor.RuntimeSize)
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported runtime file does not match the descriptor size.");
        }
        if (!string.Equals(
                AtomicFile.Sha256File(full),
                descriptor.RuntimeSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported runtime file does not match the descriptor hash.");
        }
        return full;
    }

    private static IReadOnlyList<(string Path, byte[] Bytes)> ReadExportFiles(
        string targetDirectory,
        string filesRoot,
        DrgIntegrationDescriptor descriptor)
    {
        var target = Path.GetFullPath(targetDirectory);
        var root = RequireContainedPath(target, filesRoot, "files root");
        if (!Directory.Exists(root))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported files root is missing.");
        }
        var files = new List<(string Path, byte[] Bytes)>();
        var total = 0L;
        Walk(root, string.Empty);
        if (files.Count != descriptor.FilesCount)
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported provider files do not match the descriptor file count.");
        }
        if (!string.Equals(
                DrgIntegrationJson.ComputeFilesDigest(files),
                descriptor.FilesDigest,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                "The exported provider files do not match the descriptor digest.");
        }
        return files;

        void Walk(string directory, string prefix)
        {
            if (IsLink(directory))
            {
                throw new DrgIntegrationException(
                    "drg.export-invalid",
                    "The exported provider files contain a symbolic link.");
            }
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (IsLink(entry))
                {
                    throw new DrgIntegrationException(
                        "drg.export-invalid",
                        "The exported provider files contain a symbolic link.");
                }
                var name = Path.GetFileName(entry);
                var relative = prefix.Length == 0 ? name : prefix + "/" + name;
                if (Directory.Exists(entry))
                {
                    Walk(entry, relative);
                    continue;
                }
                if (!File.Exists(entry))
                    continue;
                if (files.Count >= DrgIntegrationJson.MaxFiles)
                {
                    throw new DrgIntegrationException(
                        "drg.export-invalid",
                        "The DRG integration provider exported too many files.");
                }
                var length = new FileInfo(entry).Length;
                if (length < 0 || length > DrgIntegrationJson.MaxFileBytes)
                {
                    throw new DrgIntegrationException(
                        "drg.export-invalid",
                        "An exported provider file exceeds the bounded size.");
                }
                total += length;
                if (total > DrgIntegrationJson.MaxTotalBytes)
                {
                    throw new DrgIntegrationException(
                        "drg.export-invalid",
                        "The exported provider files exceed the bounded total size.");
                }
                var normalized = DrgIntegrationJson.NormalizeRelativePath(relative);
                files.Add((NormalizeProviderFile(normalized), File.ReadAllBytes(entry)));
            }
        }
    }

    private static string RequireContainedPath(string root, string path, string subject)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                $"The exported {subject} path is not absolute.");
        }
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(path);
        if (IsLink(rootFull))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                $"The exported {subject} path traverses a symbolic link.");
        }
        var relative = Path.GetRelativePath(rootFull, full);
        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw new DrgIntegrationException(
                "drg.export-invalid",
                $"The exported {subject} path escapes the export target.");
        }
        var current = rootFull;
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsLink(current))
            {
                throw new DrgIntegrationException(
                    "drg.export-invalid",
                    $"The exported {subject} path traverses a symbolic link.");
            }
        }
        return full;
    }

    private static bool IsLink(string path) =>
        new FileInfo(path).LinkTarget is not null
        || new DirectoryInfo(path).LinkTarget is not null;

    /// <summary>True only when the active provider's descriptor hash owns the runtime file at this path.</summary>
    internal bool IsCurrentRuntimeFile(string path) =>
        IsCurrentRuntimeFile(path, Snapshot());

    /// <summary>True when the snapshot's provider owns the runtime file at this path.</summary>
    internal bool IsCurrentRuntimeFile(string path, DrgIntegrationSnapshot snapshot) =>
        snapshot.Descriptor is { } descriptor && RuntimeMatches(descriptor, path);

    /// <summary>Reads the installed pak's marker and compares it with the active profile.</summary>
    public Task<DrgIntegrationState> InspectAsync(
        string activeProfile,
        CancellationToken ct = default) =>
        InspectAsync(activeProfile, Snapshot(), includeDigest: true, ct);

    /// <summary>Reads the marker against one provider snapshot from the caller. A read-only status
    /// surface can skip the pak digest: the Current/Stale decision compares the marker's input
    /// digest, never the artifact bytes, and the digest of a 300 MB pak is the dominant cost of a
    /// status probe. Write paths still request it for their result and backup records.</summary>
    internal async Task<DrgIntegrationState> InspectAsync(
        string activeProfile,
        DrgIntegrationSnapshot snapshot,
        bool includeDigest = true,
        CancellationToken ct = default)
    {
        var path = _layout.ModsPak;
        if (path is null || !File.Exists(path))
        {
            return new DrgIntegrationState(
                DrgIntegrationKind.None, path, null, null, null, 0, [], null,
                "No integration pak is installed.");
        }
        var codec = DrgPak.RequireCodec(_codec);
        string? PakDigest() => includeDigest ? AtomicFile.Sha256File(path) : null;
        var length = FileLength(path);
        string? cacheKey = null;
        string? cachePath = null;
        if (!includeDigest)
        {
            try
            {
                var digest = Digest(activeProfile, snapshot);
                cacheKey = string.Create(
                    System.Globalization.CultureInfo.InvariantCulture,
                    $"{length}:{File.GetLastWriteTimeUtc(path).Ticks}:{digest}:{snapshot.ProviderId}:{snapshot.ProviderVersion}:{snapshot.CacheKey}");
                cachePath = Path.Combine(_layout.LauncherRoot, ".integration-state.json");
                if (TryReadIntegrationCache(cachePath, cacheKey, path, out var cached))
                    return cached!;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                cacheKey = null;
            }
        }
        try
        {
            using var scratch = DrgScratch.Create(_layout, "marker");
            var listing = await DrgPak.ListInAsync(codec, path, scratch.Root, ct)
                .ConfigureAwait(false);
            var markerRaw = listing.Files.FirstOrDefault(file =>
                string.Equals(file, DrgLayout.MarkerPath, StringComparison.Ordinal));
            if (markerRaw is null)
            {
                return new DrgIntegrationState(
                    DrgIntegrationKind.Foreign,
                    path,
                    length,
                    PakDigest(),
                    null,
                    0,
                    [],
                    null,
                    "mods_P.pak has no Rook marker; another integrator owns it.");
            }
            await DrgPak.ExtractInAsync(
                codec,
                path,
                [new DrgPakExtractEntry(markerRaw, "marker.json")],
                scratch.Root,
                scratch.Root,
                ct).ConfigureAwait(false);
            var markerBytes = await File.ReadAllBytesAsync(
                Path.Combine(scratch.Root, "marker.json"), ct).ConfigureAwait(false);
            var marker = JsonSerializer.Deserialize<DrgIntegrationMarker>(markerBytes, Json)
                ?? throw new InvalidDataException("The Rook marker is empty.");
            if (marker.Mods is null || marker.Schema <= 0)
                throw new InvalidDataException("The Rook marker is incomplete.");
            if (!string.Equals(marker.Tool, "rook", StringComparison.Ordinal))
            {
                return new DrgIntegrationState(
                    DrgIntegrationKind.Foreign,
                    path,
                    length,
                    PakDigest(),
                    marker.Profile,
                    marker.Mods.Count,
                    marker.Mods.Select(mod => mod.Name).ToArray(),
                    marker.CreatedAt,
                    "The pak marker names a different integration tool.");
            }
            var profile = _layout.ProfileFile(activeProfile);
            var current = File.Exists(profile)
                ? Digest(activeProfile, snapshot)
                : null;
            var kind = string.Equals(marker.Profile, activeProfile, StringComparison.Ordinal)
                && string.Equals(marker.InputSha256, current, StringComparison.Ordinal)
                    ? DrgIntegrationKind.Current
                    : DrgIntegrationKind.Stale;
            var state = new DrgIntegrationState(
                kind,
                path,
                length,
                PakDigest(),
                marker.Profile,
                marker.Mods.Count,
                marker.Mods.Select(mod => mod.Name).ToArray(),
                marker.CreatedAt,
                kind == DrgIntegrationKind.Current
                    ? "The installed pak matches the active profile and game build."
                    : "The installed pak was built for a different profile, mod set, or game build.");
            WriteIntegrationCache(cachePath, cacheKey, state);
            return state;
        }
        catch (DrgPakException exception) when (DrgPak.IsCodecRefusal(exception.Code))
        {
            throw;
        }
        catch (Exception exception) when (exception is DrgPakException
            or IOException
            or JsonException
            or InvalidDataException
            or UnauthorizedAccessException)
        {
            return new DrgIntegrationState(
                DrgIntegrationKind.Invalid,
                path,
                length,
                null,
                null,
                0,
                [],
                null,
                "mods_P.pak cannot be read: " + exception.Message);
        }
    }

    /// <summary>Builds the active profile and atomically replaces <c>mods_P.pak</c>.</summary>
    public async Task<DrgApplyResult> ApplyAsync(
        string profile,
        IReadOnlyList<DrgProfileMod> mods,
        bool force,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(mods);
        await RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = EnsureProviderUsable();
        if (_isGameRunning())
        {
            throw new DrgGameRunningException(
                "Deep Rock Galactic is running. Close it before installing mods.");
        }
        var destination = _layout.ModsPak
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        if (!File.Exists(_layout.MainPak))
        {
            throw new InvalidOperationException(
                "FSD-WindowsNoEditor.pak is missing; verify the Steam install first.");
        }
        var current = await InspectAsync(profile, snapshot, ct: ct).ConfigureAwait(false);
        if ((current.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid) && !force)
        {
            throw new InvalidOperationException(
                current.Detail + " Pass --force to replace it.");
        }
        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<string>();
        DrgBackups.Capture(_layout, current, warnings);
        var runtime = snapshot.HasProvider
            ? await PlanRuntimeFileCoreAsync(snapshot, force, ct).ConfigureAwait(false)
            : null;
        var digest = Digest(profile, mods, snapshot);
        var artifact = await BuildAsync(profile, mods, digest, snapshot, warnings, ct)
            .ConfigureAwait(false);
        try
        {
            using var files = new AtomicFileSet();
            _progress?.Report(new DrgBuildProgress("Installing mods pak", "mods_P.pak", 0, 1));
            await files.CopyFromAsync(destination, artifact.Path, ct: ct).ConfigureAwait(false);
            if (runtime is { Install: true })
            {
                await files.CopyFromAsync(runtime.Path!, runtime.Source!, ct: ct)
                    .ConfigureAwait(false);
            }
            if (_isGameRunning())
            {
                throw new DrgGameRunningException(
                    "Deep Rock Galactic started while the pak was being built; close it and retry.");
            }
            files.Commit();
            _progress?.Report(new DrgBuildProgress("Installing mods pak", "mods_P.pak", 1, 1));
        }
        finally
        {
            DrgConfinement.TryDeleteFile(_layout.LauncherRoot, artifact.Path);
        }
        if (runtime is { Install: true })
        {
            warnings.Add(runtime.ReplaceForeign
                ? "Replaced a different runtime file with the provider's copy."
                : "Installed the provider's runtime file.");
        }
        return new DrgApplyResult(
            true,
            profile,
            mods.Count,
            destination,
            artifact.Size,
            artifact.Sha256,
            stopwatch.Elapsed,
            warnings);
    }

    /// <summary>Removes the integration pak and the provider's runtime file. A foreign pak is
    /// removed only with <paramref name="force"/>; a foreign runtime file is always preserved.</summary>
    public async Task<DrgUninstallResult> UninstallAsync(
        bool force,
        CancellationToken ct = default)
    {
        await RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = EnsureProviderUsable();
        if (_isGameRunning())
        {
            throw new DrgGameRunningException(
                "Deep Rock Galactic is running. Close it before removing mods.");
        }
        var path = _layout.ModsPak;
        var pakExists = path is not null && File.Exists(path);
        if (pakExists)
        {
            var state = await InspectAsync(
                _layout.ActiveProfileName() ?? "default", snapshot, ct: ct).ConfigureAwait(false);
            if ((state.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid) && !force)
            {
                throw new InvalidOperationException(
                    state.Detail + " Pass --force to remove it.");
            }
        }
        var hasProvider = snapshot.HasProvider;
        var runtime = hasProvider ? PlanRemoveRuntimeFile(snapshot.Descriptor) : null;
        var warnings = new List<string>();
        if (runtime is { Foreign: true })
        {
            warnings.Add(
                "A different runtime file remains in FSD/Binaries/Win64; it was not removed.");
        }
        if (!hasProvider && _layout.RuntimeFile is { } existing && File.Exists(existing))
        {
            warnings.Add(
                "A runtime file remains in FSD/Binaries/Win64; it was not created by this module.");
        }
        if (!pakExists && runtime is not { Remove: true })
        {
            return new DrgUninstallResult(
                false,
                path,
                "No integration pak is installed.",
                warnings);
        }
        using (var files = new AtomicFileSet())
        {
            if (pakExists)
                files.Remove(path!);
            if (runtime is { Remove: true })
                files.Remove(runtime.Path!);
            files.Commit();
        }
        var detail = pakExists && runtime is { Remove: true }
            ? "Removed the integration pak and the provider runtime file."
            : pakExists
                ? "Removed the integration pak."
                : "No integration pak was installed; removed the provider runtime file.";
        return new DrgUninstallResult(true, path, detail, warnings);
    }

    /// <summary>Builds the exact active-profile artifact and returns its path and digest. A
    /// previously built artifact for the same digest is reused, so a plan and the apply that
    /// follows it cannot disagree because the marker embedded a new timestamp.</summary>
    internal async Task<(string Path, long Size, string Sha256)> BuildArtifactAsync(
        string profile,
        IReadOnlyList<DrgProfileMod> mods,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentNullException.ThrowIfNull(mods);
        await RefreshProviderAsync(ct).ConfigureAwait(false);
        var snapshot = EnsureProviderUsable();
        var digest = Digest(profile, mods, snapshot);
        var artifact = await BuildAsync(profile, mods, digest, snapshot, [], ct)
            .ConfigureAwait(false);
        return (artifact.Path, artifact.Size, artifact.Sha256);
    }

    private async Task<DrgBuildArtifact> BuildAsync(
        string profile,
        IReadOnlyList<DrgProfileMod> mods,
        string digest,
        DrgIntegrationSnapshot snapshot,
        List<string> warnings,
        CancellationToken ct)
    {
        var codec = DrgPak.RequireCodec(_codec);
        var descriptor = snapshot.Descriptor;
        var edits = descriptor?.Edits ?? Array.Empty<DrgAssetEdit>();
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "build");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var finalPath = _layout.BuildFile(profile, digest);
        if (File.Exists(finalPath))
        {
            return new DrgBuildArtifact(
                finalPath, new FileInfo(finalPath).Length, AtomicFile.Sha256File(finalPath));
        }
        using var scratch = DrgScratch.Create(_layout, "build");
        var work = scratch.EnsureDirectory("work");
        var tree = scratch.EnsureDirectory("tree");
        var baseRoot = scratch.EnsureDirectory("base");
        try
        {
            var modListings = new List<(DrgProfileMod Mod, string Path, DrgPakListing Listing)>(mods.Count);
            var modFileTotal = 0L;
            foreach (var mod in mods)
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    throw new InvalidDataException(
                        $"The library file for '{mod.Name}' is missing ({path}).");
                }
                var listing = await DrgPak.ListInAsync(codec, path, work, ct).ConfigureAwait(false);
                modListings.Add((mod, path, listing));
                modFileTotal += listing.Files.Count;
            }

            var mainPak = _layout.MainPak
                ?? throw new InvalidOperationException("The main pak is missing.");
            var baseListing = await DrgPak.ListInAsync(codec, mainPak, work, ct).ConfigureAwait(false);
            var registryRaw = FindRaw(baseListing, "FSD/AssetRegistry.bin")
                ?? throw new InvalidDataException("FSD/AssetRegistry.bin is missing from the game pak.");
            var baseEntries = new List<DrgPakExtractEntry>
            {
                new(registryRaw, "FSD/AssetRegistry.bin"),
            };
            var editPlans = new List<(DrgAssetEdit Edit, int PatchIndex, string RelativeUasset, string RelativeUexp)>();
            var baseCounter = 0;
            for (var patchIndex = 0; patchIndex < edits.Count; patchIndex++)
            {
                ct.ThrowIfCancellationRequested();
                var patch = edits[patchIndex];
                var assetPath = patch.Path;
                var headerRaw = FindRaw(baseListing, assetPath + ".uasset");
                var bulkRaw = FindRaw(baseListing, assetPath + ".uexp");
                if (headerRaw is null || bulkRaw is null)
                {
                    if (patch.Required)
                    {
                        throw new InvalidDataException(
                            $"The game pak has no '{assetPath}'; this DRG build is not supported yet.");
                    }
                    warnings.Add($"The game pak has no '{assetPath}'; the optional patch was skipped.");
                    continue;
                }
                var stem = "patch-" + baseCounter++.ToString("x8");
                var relativeAsset = stem + ".uasset";
                var relativeBulk = stem + ".uexp";
                baseEntries.Add(new DrgPakExtractEntry(headerRaw, relativeAsset));
                baseEntries.Add(new DrgPakExtractEntry(bulkRaw, relativeBulk));
                editPlans.Add((patch, patchIndex, relativeAsset, relativeBulk));
            }
            await DrgPak.ExtractInAsync(codec, mainPak, baseEntries, baseRoot, work, ct)
                .ConfigureAwait(false);
            var registryBytes = await File.ReadAllBytesAsync(
                Path.Combine(baseRoot, "FSD", "AssetRegistry.bin"), ct).ConfigureAwait(false);
            var registry = DrgAssetRegistry.Read(registryBytes);
            var deferred = new HashSet<string>(
                edits.Select(patch => patch.Path),
                StringComparer.OrdinalIgnoreCase);
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var processed = 0L;
            _progress?.Report(new DrgBuildProgress(
                "Building mods pak", "reading the game pak", 0, modFileTotal));

            foreach (var (mod, path, listing) in modListings)
            {
                ct.ThrowIfCancellationRequested();
                var rawFiles = listing.Files;
                var rawSet = rawFiles.ToHashSet(StringComparer.Ordinal);
                var selected = new List<DrgPakExtractEntry>();
                var assetPairs = new List<string>();
                foreach (var raw in rawFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    if (++processed % 256 == 0)
                    {
                        _progress?.Report(new DrgBuildProgress(
                            "Building mods pak", mod.Name, processed, modFileTotal));
                    }
                    string normalized;
                    try
                    {
                        normalized = DrgPak.Normalize(raw, listing.MountPoint);
                    }
                    catch (DrgPakException exception)
                    {
                        warnings.Add($"{mod.Name}: {exception.Message}");
                        continue;
                    }
                    var fileName = Path.GetFileName(normalized);
                    if (fileName.Equals("AssetRegistry.bin", StringComparison.OrdinalIgnoreCase)
                        || normalized.EndsWith(".ushaderbytecode", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(normalized, DrgLayout.MetaPath, StringComparison.Ordinal)
                        || normalized.StartsWith("Rook/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (deferred.Contains(normalized))
                        continue;
                    if (!added.Add(normalized))
                        continue;
                    selected.Add(new DrgPakExtractEntry(raw, normalized));
                    if ((normalized.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            || normalized.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                        && rawSet.Contains(ReplaceExtension(raw, ".uexp")))
                    {
                        assetPairs.Add(normalized);
                    }
                }
                if (selected.Count > 0)
                {
                    await DrgPak.ExtractInAsync(codec, path, selected, tree, work, ct)
                        .ConfigureAwait(false);
                }
                foreach (var normalized in assetPairs)
                {
                    var assetPath = Path.Combine(
                        tree, normalized.Replace('/', Path.DirectorySeparatorChar));
                    try
                    {
                        var asset = new UAsset(assetPath, EngineVersion.VER_UE4_27);
                        registry.AddAsset(DrgPak.GamePath(normalized), asset);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        warnings.Add(
                            $"{mod.Name}: could not register '{normalized}': "
                            + exception.Message);
                    }
                }
                _progress?.Report(new DrgBuildProgress(
                    "Building mods pak", mod.Name, processed, modFileTotal));
            }

            foreach (var plan in editPlans)
            {
                ct.ThrowIfCancellationRequested();
                var assetPath = plan.Edit.Path;
                var assetFile = Path.Combine(
                    baseRoot,
                    plan.RelativeUasset.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (_source is not { } source)
                    {
                        throw new DrgIntegrationException(
                            "drg.provider-unavailable",
                            "The DRG integration point has no provider.");
                    }
                    await source.ApplyEditAsync(plan.Edit.Edit, assetFile, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    throw new InvalidDataException(
                        $"Cannot patch '{assetPath}': {exception.Message}", exception);
                }
                var patchedHeader = await File.ReadAllBytesAsync(assetFile, ct).ConfigureAwait(false);
                var patchedBulk = await File.ReadAllBytesAsync(
                    Path.Combine(
                        baseRoot,
                        plan.RelativeUexp.Replace('/', Path.DirectorySeparatorChar)),
                    ct).ConfigureAwait(false);
                scratch.WriteFile("tree/" + assetPath + ".uasset", patchedHeader);
                scratch.WriteFile("tree/" + assetPath + ".uexp", patchedBulk);
                _progress?.Report(new DrgBuildProgress(
                    "Patching game assets", Path.GetFileName(assetPath),
                    plan.PatchIndex + 1, edits.Count));
            }

            if (descriptor is not null)
            {
                using var exported = await ExportProviderAsync(snapshot, descriptor, ct)
                    .ConfigureAwait(false);
                foreach (var (rawPath, bytes) in exported.Files)
                {
                    var path = NormalizeProviderFile(rawPath);
                    if (added.Add(path))
                        scratch.WriteFile("tree/" + path, bytes);
                }
            }
            scratch.WriteFile("tree/FSD/AssetRegistry.bin", registry.Write());
            scratch.WriteFile("tree/" + DrgLayout.MetaPath, DrgMeta.Build(IntegrationVersion, mods));

            var marker = new DrgIntegrationMarker(
                1,
                "rook",
                IntegrationVersion,
                profile,
                digest,
                DateTimeOffset.UtcNow,
                mods.Select(mod => new DrgMarkerMod(
                    mod.Name, mod.Sha256, mod.Enabled, mod.PakVersion)).ToArray())
            {
                ProviderId = snapshot.ProviderId,
                ProviderVersion = snapshot.ProviderVersion,
                ProviderCacheKey = snapshot.CacheKey,
                ProviderFilesDigest = descriptor?.FilesDigest,
            };
            scratch.WriteFile(
                "tree/" + DrgLayout.MarkerPath,
                JsonSerializer.SerializeToUtf8Bytes(marker, Json));

            _progress?.Report(new DrgBuildProgress(
                "Finalizing mods pak", "packing", 0, 1));
            var packed = await DrgPak.PackInAsync(
                codec, tree, finalPath, "../../../", ct).ConfigureAwait(false);
            if (!File.Exists(finalPath))
                throw new DrgPakException($"The DRG pak codec did not write '{finalPath}'.");
            var size = new FileInfo(finalPath).Length;
            var hash = AtomicFile.Sha256File(finalPath);
            if (packed.Size != size
                || !string.Equals(packed.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            {
                throw new DrgPakException(
                    "The DRG pak codec pack result does not match the written artifact.");
            }
            return new DrgBuildArtifact(finalPath, size, hash);
        }
        catch (DrgPakException exception) when (DrgPak.IsCodecRefusal(exception.Code))
        {
            throw;
        }
    }

    private static string? FindRaw(DrgPakListing listing, string normalizedTarget)
    {
        if (listing.Files.Contains(normalizedTarget, StringComparer.Ordinal))
            return normalizedTarget;
        foreach (var raw in listing.Files)
        {
            try
            {
                if (string.Equals(
                        DrgPak.Normalize(raw, listing.MountPoint),
                        normalizedTarget,
                        StringComparison.Ordinal))
                {
                    return raw;
                }
            }
            catch (DrgPakException)
            {
            }
        }
        return null;
    }

    private static bool TryReadIntegrationCache(
        string path, string key, string currentPakPath, out DrgIntegrationState? state)
    {
        state = null;
        try
        {
            if (!File.Exists(path))
                return false;
            var document = AtomicFile.ReadJson<DrgIntegrationStateCache>(
                path, DrgAuditJsonContext.Default.Options);
            if (document is not { Schema: 1 }
                || !string.Equals(document.Key, key, StringComparison.Ordinal))
            {
                return false;
            }
            state = document.State with { Path = currentPakPath };
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            return false;
        }
    }

    private static DrgIntegrationState WriteIntegrationCache(
        string? path, string? key, DrgIntegrationState state)
    {
        if (path is null || key is null)
            return state;
        try
        {
            AtomicFile.WriteJson(
                path,
                new DrgIntegrationStateCache(1, key, state),
                DrgAuditJsonContext.Default.Options);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A status cache miss only costs the next pak read.
        }
        return state;
    }

    internal string Digest(string profile) => Digest(profile, Snapshot());

    internal string Digest(string profile, DrgIntegrationSnapshot snapshot)
    {
        var document = File.Exists(_layout.ProfileFile(profile))
            ? JsonSerializer.Deserialize<DrgProfileDocument>(
                File.ReadAllText(_layout.ProfileFile(profile)), Json)
            : null;
        var mods = document?.Mods?.Where(mod => mod.Enabled).ToArray() ?? [];
        return Digest(profile, mods, snapshot);
    }

    /// <summary>Hashes the exact mod set a caller is about to build, so a concurrent profile edit
    /// cannot produce a pak whose marker names a different set.</summary>
    internal string Digest(string profile, IReadOnlyList<DrgProfileMod> mods) =>
        Digest(profile, mods, Snapshot());

    internal string Digest(
        string profile,
        IReadOnlyList<DrgProfileMod> mods,
        DrgIntegrationSnapshot snapshot)
    {
        var enabled = mods
            .Where(mod => mod.Enabled)
            .Select(mod => new { mod.Name, mod.Sha256, mod.PakVersion })
            .ToArray();
        var basePak = _layout.MainPak is { } mainPak
            ? FileIdentity(mainPak)
            : "missing";
        return AtomicFile.Sha256(JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                Profile = profile,
                Mods = enabled,
                BasePak = basePak,
                BaseBuild = _baseVersion?.Invoke() ?? string.Empty,
                ProviderId = snapshot.ProviderId,
                ProviderVersion = snapshot.ProviderVersion,
                ProviderCacheKey = snapshot.CacheKey,
            },
            Json));
    }

    private static string RuntimeFileName(DrgIntegrationDescriptor descriptor)
    {
        var name = descriptor.RuntimeFileName;
        if (string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || Path.IsPathRooted(name)
            || name.Contains('/')
            || name.Contains('\\')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new DrgIntegrationException(
                "drg.provider-invalid",
                "The DRG integration provider supplied an unsafe runtime file name.");
        }
        return name;
    }

    private static bool RuntimeMatches(DrgIntegrationDescriptor descriptor, string path)
    {
        if (descriptor.RuntimeSha256 is not { Length: > 0 } expected || !File.Exists(path))
            return false;
        try
        {
            var length = new FileInfo(path).Length;
            if (descriptor.RuntimeSize > 0 && length != descriptor.RuntimeSize)
                return false;
            return string.Equals(
                AtomicFile.Sha256File(path),
                expected,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

    internal static string NormalizeProviderFile(string raw)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(raw);
        var path = raw.Replace('\\', '/').TrimStart('/');
        var segments = path.Split('/');
        if (segments.Any(segment => segment is "" or "." or "..")
            || (!path.StartsWith("FSD/", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase)))
        {
            throw new DrgIntegrationException(
                "drg.provider-invalid",
                $"The DRG integration provider supplied an unsafe pak path '{raw}'.");
        }
        return path;
    }

    private static string FileIdentity(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists
                ? $"{info.Length:x}:{info.LastWriteTimeUtc.Ticks:x}"
                : "missing";
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return "unreadable";
        }
    }

    private static long FileLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return 0;
        }
    }

    private static string ReplaceExtension(string raw, string extension)
    {
        var slash = raw.LastIndexOf('/');
        var dot = raw.LastIndexOf('.');
        return dot > slash ? raw[..dot] + extension : raw + extension;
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
            // Best effort; the caller reports the useful failure.
        }
    }

    private sealed record DrgBuildArtifact(string Path, long Size, string Sha256);
}

/// <summary>The marker embedded in a Rook-built pak.</summary>
internal sealed record DrgIntegrationMarker(
    int Schema,
    string Tool,
    string ToolVersion,
    string Profile,
    string InputSha256,
    DateTimeOffset CreatedAt,
    IReadOnlyList<DrgMarkerMod> Mods)
{
    /// <summary>The provider identity that produced this artifact, when one was present.</summary>
    public string? ProviderId { get; init; }

    /// <summary>The provider contract/version that produced this artifact.</summary>
    public string? ProviderVersion { get; init; }

    /// <summary>The provider runtime/cache identity that produced this artifact.</summary>
    public string? ProviderCacheKey { get; init; }

    /// <summary>The descriptor digest of the provider's exported extra files.</summary>
    public string? ProviderFilesDigest { get; init; }
}

/// <summary>One mod named by the marker.</summary>
internal sealed record DrgMarkerMod(
    string Name,
    string Sha256,
    bool Enabled,
    string PakVersion);

/// <summary>Small helper for the active profile name used by uninstall.</summary>
internal static class DrgLayoutExtensions
{
    /// <summary>Reads the active-profile marker without constructing a profile store.</summary>
    public static string? ActiveProfileName(this DrgLayout layout)
    {
        if (!File.Exists(layout.ActiveProfileFile))
            return null;
        var name = File.ReadAllText(layout.ActiveProfileFile).Trim();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }
}
