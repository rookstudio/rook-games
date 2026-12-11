using System.Diagnostics;
using System.Text.Json;
using Re.GameKit;
using UAssetAPI;
using UAssetAPI.UnrealTypes;

namespace Re.Eco.Drg;

/// <summary>Builds the single <c>mods_P.pak</c> the game mounts and installs it atomically. The
/// writer mirrors the established external integration: first mod wins a path conflict, the base
/// game's patched assets always win over a mod copy, mod asset registries are merged into the game
/// registry, and the cooked integration assets are added last.</summary>
public sealed class DrgIntegrator
{
    /// <summary>The integration version written into the marker.</summary>
    public const string IntegrationVersion = "1.0.0";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private sealed record AssetPatch(string Path, Action<string> Apply, bool Required = false);

    /// <summary>The complete cooked-asset edit plan. One entry is the source of truth for both the
    /// mod-path exclusion set and the base-asset patch pass.</summary>
    private static readonly AssetPatch[] Patches =
    [
        new("FSD/Content/Game/BP_PlayerControllerBase",
            DrgAssetPatcher.PatchPlayerControllerBase, Required: true),
        new("FSD/Content/Game/BP_GameInstance", DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/Game/SpaceRig/BP_PlayerController_SpaceRig",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/Game/StartMenu/Bp_StartMenu_PlayerController",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_DeepDives/ITM_DeepDives_Join",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/_MENU_ServerList",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_ServerList/WND_JoiningModded",
            DrgAssetPatcher.ReplaceModdedChecks),
        new("FSD/Content/UI/Menu_EscapeMenu/MENU_EscapeMenu",
            DrgAssetPatcher.HideModdingTabButton),
        new("FSD/Content/UI/Menu_EscapeMenu/Modding/MENU_Modding",
            DrgAssetPatcher.RedirectModdingTabItem),
        new("FSD/Content/UI/Menu_ServerList/ITM_ServerList_Entry",
            DrgAssetPatcher.PatchServerListEntry),
    ];

    private readonly DrgLayout _layout;
    private readonly Func<bool> _isGameRunning;
    private readonly Func<string?>? _baseVersion;
    private readonly IProgress<DrgBuildProgress>? _progress;

    /// <summary>Creates the integrator over one layout.</summary>
    public DrgIntegrator(
        DrgLayout layout,
        Func<bool>? isGameRunning = null,
        Func<string?>? baseVersion = null,
        IProgress<DrgBuildProgress>? progress = null)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;
        _baseVersion = baseVersion;
        _progress = progress;
    }

    /// <summary>Reads the installed pak's marker and compares it with the active profile.</summary>
    public DrgIntegrationState Inspect(string activeProfile)
    {
        var path = _layout.ModsPak;
        if (path is null || !File.Exists(path))
        {
            return new DrgIntegrationState(
                DrgIntegrationKind.None, path, null, null, null, 0, [], null,
                "No integration pak is installed.");
        }
        var length = FileLength(path);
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
                    AtomicFile.Sha256File(path),
                    null,
                    0,
                    [],
                    null,
                    "mods_P.pak has no Rook marker; Mint or another integrator owns it.");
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
                    AtomicFile.Sha256File(path),
                    marker.Profile,
                    marker.Mods.Count,
                    marker.Mods.Select(mod => mod.Name).ToArray(),
                    marker.CreatedAt,
                    "The pak marker names a different integration tool.");
            }
            var profile = _layout.ProfileFile(activeProfile);
            var current = File.Exists(profile)
                ? Digest(activeProfile)
                : null;
            var kind = string.Equals(marker.Profile, activeProfile, StringComparison.Ordinal)
                && string.Equals(marker.InputSha256, current, StringComparison.Ordinal)
                    ? DrgIntegrationKind.Current
                    : DrgIntegrationKind.Stale;
            return new DrgIntegrationState(
                kind,
                path,
                length,
                AtomicFile.Sha256File(path),
                marker.Profile,
                marker.Mods.Count,
                marker.Mods.Select(mod => mod.Name).ToArray(),
                marker.CreatedAt,
                kind == DrgIntegrationKind.Current
                    ? "The installed pak matches the active profile and game build."
                    : "The installed pak was built for a different profile, mod set, or game build.");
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
                current.Detail + " Pass --force to replace it, or remove it with Mint.");
        }
        var stopwatch = Stopwatch.StartNew();
        var warnings = new List<string>();
        DrgBackups.Capture(_layout, current, warnings);
        var hook = DrgMintHook.Plan(_layout, force);
        var digest = Digest(profile, mods);
        var artifact = await BuildAsync(profile, mods, digest, warnings, ct).ConfigureAwait(false);
        try
        {
            using var files = new AtomicFileSet();
            _progress?.Report(new DrgBuildProgress("Installing mods pak", "mods_P.pak", 0, 1));
            await files.CopyFromAsync(destination, artifact.Path, ct: ct).ConfigureAwait(false);
            if (hook.Install)
                await files.WriteAsync(hook.Path, hook.Payload, ct: ct).ConfigureAwait(false);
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
        if (hook.Install)
        {
            warnings.Add(hook.ReplaceForeign
                ? "Replaced a foreign Mint hook with Rook's bundled hook."
                : "Installed Rook's bundled Mint hook.");
        }
        if (hook.Install)
        {
            // The hook appends to this log. Replacing the DLL starts a fresh native attempt, so a
            // previous pattern-scan failure must not block the next launch forever.
            TryDelete(_layout.MintHookLog ?? string.Empty);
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

    /// <summary>Removes the integration pak and Rook's bundled hook. A foreign pak is removed only
    /// with <paramref name="force"/>; a foreign hook is always preserved.</summary>
    public DrgUninstallResult Uninstall(bool force)
    {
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
        var hook = DrgMintHook.PlanRemove(_layout);
        var warnings = new List<string>();
        if (hook.Foreign)
        {
            warnings.Add(
                "A foreign Mint hook remains in FSD/Binaries/Win64; Rook did not create it.");
        }
        if (!pakExists && !hook.Remove)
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
            if (hook.Remove)
                files.Remove(hook.Path!);
            files.Commit();
        }
        var detail = pakExists && hook.Remove
            ? "Removed the integration pak and Rook's bundled Mint hook."
            : pakExists
                ? "Removed the integration pak."
                : "No integration pak was installed; removed Rook's bundled Mint hook.";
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
        var digest = Digest(profile, mods);
        var artifact = await BuildAsync(profile, mods, digest, [], ct).ConfigureAwait(false);
        return (artifact.Path, artifact.Size, artifact.Sha256);
    }

    private async Task<DrgBuildArtifact> BuildAsync(
        string profile,
        IReadOnlyList<DrgProfileMod> mods,
        string digest,
        List<string> warnings,
        CancellationToken ct)
    {
        DrgNative.Ensure();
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
                Patches.Select(patch => patch.Path),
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
            for (var patchIndex = 0; patchIndex < Patches.Length; patchIndex++)
            {
                var patch = Patches[patchIndex];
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
                    patchIndex + 1, Patches.Length));
            }

            foreach (var (path, bytes) in DrgIntegrationAssets.ReadAll())
            {
                if (added.Add(path))
                    writer.WriteFile(path, bytes);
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
                    mod.Name, mod.Sha256, mod.Enabled, mod.PakVersion)).ToArray());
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

    internal string Digest(string profile)
    {
        var document = File.Exists(_layout.ProfileFile(profile))
            ? JsonSerializer.Deserialize<DrgProfileDocument>(
                File.ReadAllText(_layout.ProfileFile(profile)), Json)
            : null;
        var mods = document?.Mods?.Where(mod => mod.Enabled).ToArray() ?? [];
        return Digest(profile, mods);
    }

    /// <summary>Hashes the exact mod set a caller is about to build, so a concurrent profile edit
    /// cannot produce a pak whose marker names a different set.</summary>
    internal string Digest(string profile, IReadOnlyList<DrgProfileMod> mods)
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
            },
            Json));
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
    IReadOnlyList<DrgMarkerMod> Mods);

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
