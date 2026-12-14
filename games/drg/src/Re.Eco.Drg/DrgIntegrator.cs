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
    private readonly Func<IDrgIntegrationProvider?>? _provider;
    private readonly Func<ExtensionPointStatus>? _providerStatus;

    /// <summary>Creates the integrator over one layout. The optional <paramref name="provider"/>
    /// resolves late, after every startup module has registered, so a separately installed
    /// provider may supply the cooked-asset plan without the official module depending on it.
    /// <paramref name="providerStatus"/> distinguishes absence from a refused point.</summary>
    public DrgIntegrator(
        DrgLayout layout,
        Func<bool>? isGameRunning = null,
        Func<string?>? baseVersion = null,
        IProgress<DrgBuildProgress>? progress = null,
        Func<IDrgIntegrationProvider?>? provider = null,
        Func<ExtensionPointStatus>? providerStatus = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
        _baseVersion = baseVersion;
        _progress = progress;
        _provider = provider;
        _providerStatus = providerStatus;
    }

    /// <summary>The provider, or null in the official-only composition or a refused point.</summary>
    internal IDrgIntegrationProvider? Provider => _provider?.Invoke();

    /// <summary>The point-level status supplied by the composition; ready when unwired.</summary>
    public ExtensionPointStatus ProviderStatus =>
        _providerStatus?.Invoke() ?? ExtensionPointStatus.Ready;

    /// <summary>One immutable view for an operation. Provider identity and runtime bytes are
    /// fixed here so a build digest, marker and install plan name the same provider.</summary>
    public DrgIntegrationSnapshot Snapshot()
    {
        var status = ProviderStatus;
        if (status != ExtensionPointStatus.Ready)
        {
            return new DrgIntegrationSnapshot(
                status, null, string.Empty, string.Empty, string.Empty,
                DrgIntegrationPoint.Refusal(status));
        }

        try
        {
            if (Provider is not { } provider)
            {
                return new DrgIntegrationSnapshot(
                    ExtensionPointStatus.Ready, null, string.Empty, string.Empty, string.Empty);
            }

            var runtime = provider.RuntimeFile;
            var key = runtime is { Length: > 0 }
                ? AtomicFile.Sha256(runtime)
                : "no-runtime";
            return new DrgIntegrationSnapshot(
                ExtensionPointStatus.Ready,
                provider,
                provider.Id,
                provider.Version,
                key);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new DrgIntegrationSnapshot(
                ExtensionPointStatus.Misconfigured,
                null,
                string.Empty,
                string.Empty,
                string.Empty,
                "The DRG integration provider failed to supply its plan: " + exception.Message);
        }
    }

    /// <summary>True when a provider supplied an integration plan.</summary>
    internal bool HasProvider => Provider is not null;

    /// <summary>Refuses a write when the provider point is conflicted, denied, misconfigured or
    /// throwing. Absence stays valid: the official module builds a plain pak.</summary>
    internal DrgIntegrationSnapshot EnsureProviderUsable()
    {
        var snapshot = Snapshot();
        if (snapshot.Refusal is { } refusal)
        {
            throw new DrgIntegrationException(
                DrgIntegrationPoint.Code(snapshot.Status), refusal);
        }
        return snapshot;
    }

    /// <summary>Plans a runtime-file write from the provider without touching the game directory.</summary>
    internal DrgRuntimeFilePlan? PlanRuntimeFile(bool force)
    {
        var provider = Snapshot().Provider;
        return provider is null ? null : PlanRuntimeFile(provider, force);
    }

    private DrgRuntimeFilePlan PlanRuntimeFile(IDrgIntegrationProvider provider, bool force)
    {
        if (provider.RuntimeFile is not { Length: > 0 } payload)
            return new DrgRuntimeFilePlan(null, false, false, []);
        _ = RuntimeFileName(provider);
        var path = _layout.RuntimeFile
            ?? throw new InvalidOperationException("Deep Rock Galactic is not installed.");
        if (File.Exists(path))
        {
            if (RuntimeMatches(provider, path))
                return new DrgRuntimeFilePlan(path, false, false, payload);
            if (!force)
            {
                throw new InvalidOperationException(
                    "A different runtime file is already installed at "
                    + $"'{path}'. Pass --force to replace it.");
            }
            return new DrgRuntimeFilePlan(path, true, true, payload);
        }
        return new DrgRuntimeFilePlan(path, true, false, payload);
    }

    private DrgRuntimeFileRemoval PlanRemoveRuntimeFile(IDrgIntegrationProvider provider)
    {
        var path = _layout.RuntimeFile;
        if (path is null || !File.Exists(path))
            return new DrgRuntimeFileRemoval(null, false, false);
        return RuntimeMatches(provider, path)
            ? new DrgRuntimeFileRemoval(path, true, false)
            : new DrgRuntimeFileRemoval(path, false, true);
    }

    /// <summary>Writes the provider runtime file into the launcher cache for a deployment plan,
    /// or null when no provider supplied one.</summary>
    internal string? MaterializeRuntimeFile()
    {
        var provider = Snapshot().Provider;
        if (provider?.RuntimeFile is not { Length: > 0 } payload)
            return null;
        var name = RuntimeFileName(provider);
        DrgConfinement.EnsureDirectory(_layout.CacheRoot, "runtime");
        var relative = "runtime/" + name;
        var expected = AtomicFile.Sha256(payload);
        var path = Path.Combine(_layout.CacheRoot, "runtime", name);
        if (!File.Exists(path)
            || !string.Equals(
                AtomicFile.Sha256File(path), expected, StringComparison.Ordinal))
        {
            DrgConfinement.WriteFile(_layout.CacheRoot, relative, payload);
        }
        return path;
    }

    /// <summary>True only when the active provider's bytes own the runtime file at this path.</summary>
    internal bool IsCurrentRuntimeFile(string path) =>
        IsCurrentRuntimeFile(path, Snapshot());

    /// <summary>True when the snapshot's provider owns the runtime file at this path.</summary>
    internal bool IsCurrentRuntimeFile(string path, DrgIntegrationSnapshot snapshot) =>
        snapshot.Provider is { } provider && RuntimeMatches(provider, path);

    /// <summary>Reads the installed pak's marker and compares it with the active profile.</summary>
    public DrgIntegrationState Inspect(string activeProfile) =>
        Inspect(activeProfile, Snapshot());

    /// <summary>Reads the marker against one provider snapshot from the caller. A read-only status
    /// surface can skip the pak digest: the Current/Stale decision compares the marker's input
    /// digest, never the artifact bytes, and the digest of a 300 MB pak is the dominant cost of a
    /// status probe. Write paths still request it for their result and backup records.</summary>
    internal DrgIntegrationState Inspect(
        string activeProfile, DrgIntegrationSnapshot snapshot, bool includeDigest = true)
    {
        var path = _layout.ModsPak;
        if (path is null || !File.Exists(path))
        {
            return new DrgIntegrationState(
                DrgIntegrationKind.None, path, null, null, null, 0, [], null,
                "No integration pak is installed.");
        }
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
                    $"{length}:{File.GetLastWriteTimeUtc(path).Ticks}:{digest}:{snapshot.Provider?.Id}:{snapshot.Provider?.Version}:{snapshot.CacheKey}");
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
            using var pak = DrgPak.Open(path);
            var markerBytes = pak.Read(DrgLayout.MarkerPath);
            if (markerBytes is null)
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
        var current = Inspect(profile);
        if ((current.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid) && !force)
        {
            throw new InvalidOperationException(
                current.Detail + " Pass --force to replace it.");
        }
        var provider = snapshot.Provider;
        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<string>();
        DrgBackups.Capture(_layout, current, warnings);
        var runtime = provider is null ? null : PlanRuntimeFile(provider, force);
        var digest = Digest(profile, mods, snapshot);
        var artifact = await BuildAsync(profile, mods, digest, snapshot, warnings, ct)
            .ConfigureAwait(false);
        try
        {
            using var files = new AtomicFileSet();
            _progress?.Report(new DrgBuildProgress("Installing mods pak", "mods_P.pak", 0, 1));
            await files.CopyFromAsync(destination, artifact.Path, ct: ct).ConfigureAwait(false);
            if (runtime is { Install: true })
                await files.WriteAsync(runtime.Path!, runtime.Payload, ct: ct).ConfigureAwait(false);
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
    public DrgUninstallResult Uninstall(bool force)
    {
        _ = EnsureProviderUsable();
        if (_isGameRunning())
        {
            throw new DrgGameRunningException(
                "Deep Rock Galactic is running. Close it before removing mods.");
        }
        var path = _layout.ModsPak;
        var pakExists = path is not null && File.Exists(path);
        if (pakExists)
        {
            var state = Inspect(_layout.ActiveProfileName() ?? "default");
            if ((state.Kind is DrgIntegrationKind.Foreign or DrgIntegrationKind.Invalid) && !force)
            {
                throw new InvalidOperationException(
                    state.Detail + " Pass --force to remove it.");
            }
        }
        var provider = Provider;
        var runtime = provider is null ? null : PlanRemoveRuntimeFile(provider);
        var warnings = new List<string>();
        if (runtime is { Foreign: true })
        {
            warnings.Add(
                "A different runtime file remains in FSD/Binaries/Win64; it was not removed.");
        }
        if (provider is null && _layout.RuntimeFile is { } existing && File.Exists(existing))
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
        DrgNative.Ensure();
        var provider = snapshot.Provider;
        var edits = provider?.Edits ?? Array.Empty<DrgAssetEdit>();
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "build");
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot, "cache");
        var finalPath = _layout.BuildFile(profile, digest);
        if (File.Exists(finalPath))
        {
            return new DrgBuildArtifact(
                finalPath, new FileInfo(finalPath).Length, AtomicFile.Sha256File(finalPath));
        }
        var buildRelative = DrgConfinement.Relative(_layout.LauncherRoot, finalPath);
        // PakBuilder and UAssetAPI write by path, so their scratch tree lives outside launcher
        // state. Only the finished pak is staged through the confined launcher root.
        var scratch = Directory.CreateTempSubdirectory("rook-drg-build-").FullName;
        var scratchPak = Path.Combine(scratch, "mods_P.pak");
        try
        {
            var modFileTotal = 0L;
            foreach (var mod in mods)
            {
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    throw new InvalidDataException(
                        $"The library file for '{mod.Name}' is missing ({path}).");
                }
                using var pak = DrgPak.Open(path);
                modFileTotal += pak.Files().Count;
            }
            await using var output = new FileStream(
                scratchPak, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                81920, FileOptions.Asynchronous);
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(output, PakVersion.V11, "../../../");
            using var game = DrgPak.Open(_layout.MainPak
                ?? throw new InvalidOperationException("The main pak is missing."));
            var registryBytes = game.Read("FSD/AssetRegistry.bin")
                ?? throw new InvalidDataException("FSD/AssetRegistry.bin is missing from the game pak.");
            var registry = DrgAssetRegistry.Read(registryBytes);
            var deferred = new HashSet<string>(
                edits.Select(patch => patch.Path),
                StringComparer.OrdinalIgnoreCase);
            var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assetCounter = 0;
            var processed = 0L;
            _progress?.Report(new DrgBuildProgress(
                "Building mods pak", "reading the game pak", 0, modFileTotal));

            foreach (var mod in mods)
            {
                ct.ThrowIfCancellationRequested();
                var path = _layout.LibraryFile(mod.Sha256);
                if (!File.Exists(path))
                {
                    throw new InvalidDataException(
                        $"The library file for '{mod.Name}' is missing ({path}).");
                }
                using var pak = DrgPak.Open(path);
                var rawFiles = pak.Files();
                var rawSet = rawFiles.ToHashSet(StringComparer.Ordinal);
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
                        normalized = pak.Normalize(raw);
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
                    var bytes = pak.Read(raw)
                        ?? throw new DrgPakException(
                            $"'{raw}' disappeared from '{path}' while reading.");
                    if ((normalized.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                            || normalized.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                        && rawSet.Contains(ReplaceExtension(raw, ".uexp")))
                    {
                        var bulk = pak.Read(ReplaceExtension(raw, ".uexp"));
                        if (bulk is not null)
                        {
                            var assetPath = Path.Combine(
                                scratch, "asset-" + assetCounter++.ToString("x8") + ".uasset");
                            File.WriteAllBytes(assetPath, bytes);
                            File.WriteAllBytes(Path.ChangeExtension(assetPath, ".uexp"), bulk);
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
                    }
                    writer.WriteFile(normalized, bytes);
                }
                _progress?.Report(new DrgBuildProgress(
                    "Building mods pak", mod.Name, processed, modFileTotal));
            }

            var baseCounter = 0;
            for (var patchIndex = 0; patchIndex < edits.Count; patchIndex++)
            {
                var patch = edits[patchIndex];
                ct.ThrowIfCancellationRequested();
                var assetPath = patch.Path;
                var header = game.Read(assetPath + ".uasset");
                var bulk = game.Read(assetPath + ".uexp");
                if (header is null || bulk is null)
                {
                    if (patch.Required)
                    {
                        throw new InvalidDataException(
                            $"The game pak has no '{assetPath}'; this DRG build is not supported yet.");
                    }
                    warnings.Add($"The game pak has no '{assetPath}'; the optional patch was skipped.");
                    continue;
                }
                var stem = Path.Combine(scratch, "base-" + baseCounter++.ToString("x8"));
                var assetFile = stem + ".uasset";
                File.WriteAllBytes(assetFile, header);
                File.WriteAllBytes(stem + ".uexp", bulk);
                try
                {
                    patch.Apply(assetFile);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    throw new InvalidDataException(
                        $"Cannot patch '{assetPath}': {exception.Message}", exception);
                }
                writer.WriteFile(assetPath + ".uasset", File.ReadAllBytes(assetFile));
                writer.WriteFile(assetPath + ".uexp", File.ReadAllBytes(stem + ".uexp"));
                _progress?.Report(new DrgBuildProgress(
                    "Patching game assets", Path.GetFileName(assetPath),
                    patchIndex + 1, edits.Count));
            }

            if (provider is not null)
            {
                foreach (var (rawPath, bytes) in provider.Files)
                {
                    var path = NormalizeProviderFile(rawPath);
                    if (added.Add(path))
                        writer.WriteFile(path, bytes);
                }
            }
            writer.WriteFile("FSD/AssetRegistry.bin", registry.Write());
            writer.WriteFile(DrgLayout.MetaPath, DrgMeta.Build(IntegrationVersion, mods));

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
            };
            writer.WriteFile(DrgLayout.MarkerPath,
                JsonSerializer.SerializeToUtf8Bytes(marker, Json));
            writer.WriteIndex();
            output.Flush(flushToDisk: true);
            await output.DisposeAsync().ConfigureAwait(false);

            _progress?.Report(new DrgBuildProgress(
                "Finalizing mods pak", "computing sha256", 0, 1));
            var size = new FileInfo(scratchPak).Length;
            var hash = AtomicFile.Sha256File(scratchPak);
            await using (var source = new FileStream(
                scratchPak, FileMode.Open, FileAccess.Read, FileShare.Read,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                using var files = DrgConfinement.Files(_layout.LauncherRoot);
                await files.WriteAsync(
                    buildRelative,
                    source,
                    DrgConfinement.ExistingMode(finalPath) ?? DrgConfinement.DefaultMode,
                    replace: true,
                    ct: ct).ConfigureAwait(false);
                await files.CommitAsync(ct).ConfigureAwait(false);
            }
            return new DrgBuildArtifact(finalPath, size, hash);
        }
        finally
        {
            TryDeleteScratch(scratch);
        }
    }

    private static void TryDeleteScratch(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; the scratch tree is outside launcher state.
        }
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

    private string Digest(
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

    private static string RuntimeFileName(IDrgIntegrationProvider provider)
    {
        var name = provider.RuntimeFileName;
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

    private static bool RuntimeMatches(IDrgIntegrationProvider provider, string path)
    {
        if (!File.Exists(path) || provider.RuntimeFile is not { Length: > 0 } payload)
            return false;
        try
        {
            return string.Equals(
                AtomicFile.Sha256File(path),
                AtomicFile.Sha256(payload),
                StringComparison.Ordinal);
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
