using System.Buffers;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Classifies every Minecraft instance for a platform backup. Rook-managed instances read
/// the durable mod desired state and their sealed user-data roots; Prism-managed instances are
/// discovered from their own launcher layout and classified from the launcher's <c>.index</c>
/// metadata. Only local state is read: no network metadata is fetched and no file is written.</summary>
internal sealed class MinecraftBackupGame
{
    /// <summary>The module setting that pins Prism instance discovery, bypassing the probe.</summary>
    internal const string PrismInstancesSetting = "RL_PRISM_INSTANCES";

    /// <summary>The maximum number of Prism instances one describe may enumerate.</summary>
    internal const int PrismInstanceLimit = 64;

    private static readonly string[] PrismLaunchers =
        ["PrismLauncher", "ElyPrismLauncher", "MultiMC"];

    private static readonly string[] UserDirectories =
        ["saves", "config", "resourcepacks", "shaderpacks", "screenshots"];

    private static readonly string[] UserFiles = ["options.txt", "servers.dat"];

    private static readonly EnumerationOptions UserTree = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    // A new instance has metadata but no files. Advertise a checkpoint only once
    // there is state to protect, without hashing the entire generation on every inspect.
    internal bool HasBackupData(MinecraftInstance instance, MinecraftModDesiredState? state)
    {
        var root = Path.Combine(_workspace.World, instance.StorageRoot);
        try
        {
            if (!Directory.Exists(root)) return false;
            if (IsLink(root)) return true;
            foreach (var file in UserFiles)
                if (File.Exists(Path.Combine(root, file))) return true;
            var mods = Path.Combine(root, "mods");
            if (Directory.Exists(mods) && (IsLink(mods) || Directory.EnumerateFiles(mods).Any(IsModJar)))
                return true;
            foreach (var directory in UserDirectories)
            {
                var path = Path.Combine(root, directory);
                if (Directory.Exists(path) && (IsLink(path) || Directory.EnumerateFiles(path, "*", UserTree).Any()))
                    return true;
            }
            // Some loaders run directly from an immutable generation, with no mods/
            // projection. Old generations may remain on disk after disabling all mods.
            if ((state?.Pending ?? state?.Active) is { } current)
            {
                foreach (var item in current.Recipe.Items)
                {
                    if (PathSafety.TryRelative(item.Target, out var relative)
                        && File.Exists(PathSafety.CombineWithin(root, relative)))
                        return true;
                }
            }
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Unreadable state is not an empty instance. Let the checkpoint report the failure.
            return true;
        }
    }

    // Generated install state is rebuilt by install/repair, so a backup must never bundle it. The
    // exclusion is recorded with a reason so an omission is visible in the manifest.
    private static readonly (string Name, string Reason)[] GeneratedTrees =
    [
        ("libraries", "generated runtime libraries rebuilt from the version metadata"),
        ("assets", "generated game assets rebuilt from the version metadata"),
        ("versions", "generated version jars and metadata rebuilt by install"),
        ("natives", "generated native libraries rebuilt by install"),
        ("logs", "diagnostic output, never personal state"),
        ("crash-reports", "diagnostic output, never personal state"),
    ];

    private static readonly StringComparer PathComparison = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private readonly Func<IStore> _store;
    private readonly KernelWorkspace _workspace;
    private readonly ISaveGame _saves;
    private readonly string? _prismInstances;
    private readonly Func<string, string?> _environment;
    private readonly HttpClient? _http;
    private readonly string _scratchDirectory;

    internal MinecraftBackupGame(
        Func<IStore> store,
        KernelWorkspace workspace,
        ISaveGame saves,
        string? prismInstances = null,
        Func<string, string?>? environment = null,
        HttpClient? http = null,
        string? scratchDirectory = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _saves = saves ?? throw new ArgumentNullException(nameof(saves));
        _prismInstances = string.IsNullOrWhiteSpace(prismInstances) ? null : prismInstances.Trim();
        _environment = environment ?? Environment.GetEnvironmentVariable;
        _http = http;
        _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
            ? Path.Combine(workspace.Root, ".rook-minecraft-scratch")
            : Path.GetFullPath(scratchDirectory);
    }

    /// <summary>Describes one set per Rook instance and one set per Prism instance. An absent
    /// installation returns an empty list.</summary>
    internal async Task<IReadOnlyList<BackupSet>> DescribeAsync(CancellationToken ct = default)
    {
        var sets = new List<BackupSet>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await AddRookSetsAsync(sets, ids, ct).ConfigureAwait(false);
        await AddPrismSetsAsync(sets, ids, ct).ConfigureAwait(false);
        return sets;
    }

    /// <summary>Re-fetches every remote jar into its current instance path. Rook generation
    /// locators use Modrinth's immutable version id; Prism entries carry their download URL.
    /// Bundled items are already on disk and are never copied again.</summary>
    public async Task<BackupRestoreResult> RestoreAsync(
        BackupRestoreContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var fetched = 0;
        var warnings = new List<string>();
        var failures = new List<string>();
        // Restore targets are absolute and may sit outside an instance root, so every write is
        // confined to the nearest root the sets actually declare; a target below none is refused
        // rather than widened to a parent the game never named.
        var roots = context.Sets
            .Select(set => set.Root)
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Select(Path.GetFullPath)
            .Distinct(PathComparison)
            .ToArray();
        var remote = context.Sets.SelectMany(set => set.Items)
            .Where(item => item.Class == BackupContentClass.RemoteContent
                && !item.Bundled && item.Remote is not null)
            .ToArray();
        // The recovery path calls a restore with AllowNetwork false. Fetching here would ignore the
        // caller's consent and reach the network from a path that promised not to; the local half of
        // the restore is still truthful, and a later repair may fetch.
        if (!context.AllowNetwork)
        {
            foreach (var item in remote)
            {
                warnings.Add(
                    $"{item.SourcePath}: not fetched because network access is disabled for this "
                    + "restore; run 'instance repair --allow-sources' to fetch it.");
            }
            return new BackupRestoreResult(0, 0, warnings, failures);
        }
        foreach (var item in remote)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (await FetchAsync(item, roots, ct).ConfigureAwait(false))
                    fetched++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add($"{item.SourcePath}: {exception.Message}");
            }
        }
        return new BackupRestoreResult(0, fetched, warnings, failures);
    }

    private async Task<bool> FetchAsync(
        BackupRestoreItem item,
        IReadOnlyList<string> roots,
        CancellationToken ct)
    {
        var remote = item.Remote
            ?? throw new InvalidOperationException("A remote backup item has no locator.");
        var target = Path.GetFullPath(item.SourcePath);
        var root = NearestDeclaredRoot(target, roots)
            ?? throw new PathSafetyException(
                $"Restore target '{target}' is outside every declared backup set root.");
        var relative = Path.GetRelativePath(root, target).Replace('\\', '/');
        if (File.Exists(target)
            && string.Equals(
                Sha256File(target), remote.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var http = _http
            ?? throw new InvalidOperationException(
                "Minecraft backup restore needs an HTTP client to re-fetch remote jars.");
        var url = await ResolveDownloadAsync(remote.Locator, http, ct).ConfigureAwait(false);
        // The download is verified before the target appears. It lands in a scratch file outside
        // the restore tree so no partially fetched bytes are ever written below a declared root.
        Directory.CreateDirectory(_scratchDirectory);
        var temporary = Path.Combine(
            _scratchDirectory, $"rook-restore-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var response = await http.GetAsync(
                       url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync(ct)
                    .ConfigureAwait(false);
                await using var output = new FileStream(
                    temporary,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            }
            var actual = Sha256File(temporary);
            if (!string.Equals(actual, remote.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Remote mod '{Path.GetFileName(target)}' has SHA-256 "
                    + $"{Prefix(actual)}, expected {Prefix(remote.Sha256)}.");
            }
            using var set = new ConfinedFileSet(root);
            await using (var staged = File.OpenRead(temporary))
            {
                await set.WriteAsync(relative, staged, ct: ct).ConfigureAwait(false);
            }
            await set.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
        }
        return true;
    }

    private static string? NearestDeclaredRoot(string target, IReadOnlyList<string> roots)
    {
        string? nearest = null;
        foreach (var root in roots)
        {
            if (!PathSafety.IsWithin(root, target))
                continue;
            if (nearest is null || root.Length > nearest.Length)
                nearest = root;
        }
        return nearest;
    }

    private static async Task<Uri> ResolveDownloadAsync(
        string locator,
        HttpClient http,
        CancellationToken ct)
    {
        if (Uri.TryCreate(locator, UriKind.Absolute, out var direct)
            && direct.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(direct.UserInfo))
        {
            return direct;
        }

        var parts = locator.Split(':', 3);
        if (parts.Length != 3
            || !string.Equals(parts[0], "modrinth", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(parts[2]))
        {
            throw new InvalidDataException(
                $"Remote locator '{locator}' is not a Modrinth version or an HTTPS URL.");
        }

        var version = Uri.EscapeDataString(parts[2]);
        using var response = await http.GetAsync(
                "https://api.modrinth.com/v2/version/" + version,
                ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array
            || files.GetArrayLength() == 0
            || !files[0].TryGetProperty("url", out var urlValue)
            || urlValue.GetString() is not { } url
            || !Uri.TryCreate(url, UriKind.Absolute, out var result)
            || result.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(result.UserInfo))
        {
            throw new InvalidDataException(
                $"Modrinth version '{parts[2]}' has no usable HTTPS download.");
        }
        return result;
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private async Task AddRookSetsAsync(
        List<BackupSet> sets,
        HashSet<string> ids,
        CancellationToken ct)
    {
        var store = _store();
        var instances = await new MinecraftInstanceRegistry(store).ListAsync(ct)
            .ConfigureAwait(false);
        if (instances.Count == 0)
            return;

        var saveSets = await _saves.ListAsync(ct).ConfigureAwait(false);
        var savesByInstance = saveSets
            .Where(set => string.Equals(set.GameId, MinecraftReadiness.EcosystemId, StringComparison.Ordinal))
            .GroupBy(set => set.InstanceId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            var root = Path.GetFullPath(Path.Combine(_workspace.World, instance.StorageRoot));
            if (!Directory.Exists(root) || IsLink(root))
                continue;

            var items = new List<BackupItem>();
            var seen = new HashSet<string>(PathComparison);
            var warnings = new List<string>();
            var state = await ReadModStateAsync(store, instance.Id, ct)
                .ConfigureAwait(false);
            var generationNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var lockState = state.Pending ?? state.Active;
            if (lockState is not null)
            {
                await AddGenerationItemsAsync(
                        root, lockState, items, seen, generationNames, warnings, ct)
                    .ConfigureAwait(false);
            }

            AddStrayMods(root, generationNames, items, seen, warnings);
            AddUserData(root, savesByInstance.GetValueOrDefault(instance.Id), items, seen, warnings);
            AddGeneratedExclusions(root, items);

            var displayName = string.IsNullOrWhiteSpace(instance.DisplayName)
                ? instance.Id
                : instance.DisplayName;
            var setId = UniqueId(ids, SafeId(instance.Id));
            sets.Add(new BackupSet(setId, displayName, root, items)
            {
                RestoreHint =
                    $"rl minecraft instance repair {instance.Id} --allow-sources all",
                Warnings = warnings,
            });
        }
    }

    private static async Task<MinecraftModDesiredState> ReadModStateAsync(
        IStore store,
        string instanceId,
        CancellationToken ct)
    {
        try
        {
            return await store.GetAsync<MinecraftModDesiredState>(
                    new EntityRef(MinecraftModDesiredState.ComponentId, instanceId), ct)
                .ConfigureAwait(false)
                ?? new MinecraftModDesiredState();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidDataException(
                $"The mod desired state for '{instanceId}' could not be read: "
                + exception.Message,
                exception);
        }
    }

    private static async Task AddGenerationItemsAsync(
        string root,
        ResolvedModLock lockState,
        List<BackupItem> items,
        HashSet<string> seen,
        HashSet<string> generationNames,
        List<string> warnings,
        CancellationToken ct)
    {
        var artifacts = new Dictionary<(string Provider, string ProjectId, string FileId), ModArtifact>();
        foreach (var pin in lockState.Mods)
        {
            if (!pin.Enabled)
                continue;
            var artifact = pin.Artifact;
            artifacts[(artifact.Provider, artifact.ProjectId, artifact.FileId)] = artifact;
        }

        foreach (var item in lockState.Recipe.Items)
        {
            ct.ThrowIfCancellationRequested();
            if (!PathSafety.TryRelative(item.Target, out var relative))
            {
                warnings.Add(
                    $"Generation item '{item.Target}' is not a safe relative path and was omitted.");
                continue;
            }

            string path;
            try
            {
                path = PathSafety.CombineWithin(root, relative);
            }
            catch (PathSafetyException exception)
            {
                warnings.Add($"Generation item '{item.Target}' was omitted: {exception.Message}");
                continue;
            }

            generationNames.Add(Path.GetFileName(relative));

            if (Directory.Exists(path))
            {
                warnings.Add(
                    $"Generation item '{item.Target}' is a directory, not a file, and was omitted.");
                continue;
            }

            if (File.Exists(path))
            {
                if (IsLink(path))
                {
                    warnings.Add($"Generation item '{item.Target}' is a symbolic link and was omitted.");
                    continue;
                }

                if (!TryPromise(item.Promise, out var algorithm, out var digest))
                {
                    warnings.Add(
                        $"Generation item '{item.Target}' has an unreadable digest "
                        + $"'{item.Promise}'; it is bundled as local content.");
                    AddExisting(items, seen, path, BackupContentClass.LocalContent,
                        "generation digest could not be interpreted");
                    continue;
                }

                var (actual, sha256) = await HashAsync(path, algorithm, ct).ConfigureAwait(false);
                if (!string.Equals(actual, digest, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add(
                        $"Generation item '{item.Target}' was modified after install "
                        + $"(expected {Prefix(digest)}, actual {Prefix(actual)}); it is bundled "
                        + "as local content.");
                    AddExisting(items, seen, path, BackupContentClass.LocalContent,
                        "content differs from the generation's recorded digest");
                    continue;
                }

                if (!seen.Add(path))
                    continue;
                items.Add(new BackupItem(
                    path,
                    BackupContentClass.RemoteContent,
                    Remote: new BackupRemoteArtifact(Locator(item), sha256)));
                continue;
            }

            var key = (item.Provider, item.ProjectId, item.FileId);
            var sha256OfMissing = artifacts.TryGetValue(key, out var pinned)
                && TrySha256(pinned.Hashes, out var known)
                    ? known
                    : null;
            if (sha256OfMissing is null)
            {
                warnings.Add(
                    $"Generation item '{item.Target}' is missing and publishes no SHA-256; it "
                    + "cannot be re-fetched by the platform and was omitted.");
                continue;
            }

            if (!seen.Add(path))
                continue;
            items.Add(new BackupItem(
                path,
                BackupContentClass.RemoteContent,
                "not present locally; re-fetch the pinned artifact at restore",
                new BackupRemoteArtifact(Locator(item), sha256OfMissing)));
        }
    }

    private static void AddStrayMods(
        string root,
        HashSet<string> generationNames,
        List<BackupItem> items,
        HashSet<string> seen,
        List<string> warnings)
    {
        var mods = Path.Combine(root, "mods");
        if (!Directory.Exists(mods) || IsLink(mods))
            return;

        string[] files;
        try
        {
            files = Directory.GetFiles(mods);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"The instance's mods directory could not be read: {exception.Message}");
            return;
        }

        foreach (var file in files.OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            if (!IsModJar(name) || generationNames.Contains(name))
                continue;
            if (IsLink(file))
            {
                warnings.Add($"Mods file '{name}' is a symbolic link and was omitted.");
                continue;
            }
            AddExisting(
                items, seen, file, BackupContentClass.LocalContent,
                "not part of the active mod generation; bundled as local content");
        }
    }

    private static void AddUserData(
        string root,
        SaveSet? saves,
        List<BackupItem> items,
        HashSet<string> seen,
        List<string> warnings)
    {
        if (saves is not null)
        {
            foreach (var saveRoot in saves.Roots)
                AddExisting(items, seen, saveRoot.Path, BackupContentClass.LocalContent, warnings);
        }

        foreach (var directory in UserDirectories)
            AddExisting(
                items, seen, Path.Combine(root, directory), BackupContentClass.LocalContent, warnings);
        foreach (var file in UserFiles)
            AddExisting(
                items, seen, Path.Combine(root, file), BackupContentClass.LocalContent, warnings);
    }

    private static void AddGeneratedExclusions(string root, List<BackupItem> items)
    {
        foreach (var (name, reason) in GeneratedTrees)
        {
            var path = Path.Combine(root, name);
            if (Directory.Exists(path))
                items.Add(new BackupItem(path, BackupContentClass.Excluded, reason));
        }
    }

    private async Task AddPrismSetsAsync(
        List<BackupSet> sets,
        HashSet<string> ids,
        CancellationToken ct)
    {
        foreach (var instance in DiscoverPrismInstances())
        {
            ct.ThrowIfCancellationRequested();
            var items = new List<BackupItem>();
            var seen = new HashSet<string>(PathComparison);
            var warnings = new List<string>();
            var name = Path.GetFileName(instance);

            AddExisting(
                items, seen, Path.Combine(instance, "instance.cfg"),
                BackupContentClass.Metadata, warnings);
            AddExisting(
                items, seen, Path.Combine(instance, "mmc-pack.json"),
                BackupContentClass.Metadata, warnings);
            var game = PrismGameDirectory(instance);
            var indexRoots = new[]
            {
                Path.Combine(instance, ".index"),
                Path.Combine(instance, "mods", ".index"),
                Path.Combine(game, "mods", ".index"),
            };
            foreach (var indexRoot in indexRoots.Distinct(PathComparison))
            {
                AddExisting(
                    items, seen, indexRoot,
                    BackupContentClass.Metadata, warnings);
            }

            var index = ReadIndexes(indexRoots, warnings);
            await AddPrismModsAsync(instance, game, index, items, seen, warnings, ct)
                .ConfigureAwait(false);

            foreach (var directory in UserDirectories)
                AddExisting(
                    items, seen, Path.Combine(game, directory),
                    BackupContentClass.LocalContent, warnings);
            foreach (var file in UserFiles)
                AddExisting(
                    items, seen, Path.Combine(game, file),
                    BackupContentClass.LocalContent, warnings);
            AddGeneratedExclusions(game, items);

            var setId = UniqueId(ids, "prism-" + Slug(name));
            sets.Add(new BackupSet(setId, PrismDisplayName(instance), instance, items)
            {
                Warnings = warnings,
            });
        }
    }

    private static async Task AddPrismModsAsync(
        string instance,
        string game,
        IReadOnlyDictionary<string, PrismIndexEntry> index,
        List<BackupItem> items,
        HashSet<string> seen,
        List<string> warnings,
        CancellationToken ct)
    {
        var directories = new[]
            {
                Path.Combine(game, "mods"),
                Path.Combine(instance, "mods"),
            }
            .Distinct(PathComparison);

        foreach (var mods in directories)
        {
            if (!Directory.Exists(mods) || IsLink(mods))
                continue;

            string[] files;
            try
            {
                files = Directory.GetFiles(mods);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add(
                    $"The Prism instance's mods directory could not be read: {exception.Message}");
                continue;
            }

            await AddPrismModFilesAsync(index, files, items, seen, warnings, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task AddPrismModFilesAsync(
        IReadOnlyDictionary<string, PrismIndexEntry> index,
        string[] files,
        List<BackupItem> items,
        HashSet<string> seen,
        List<string> warnings,
        CancellationToken ct)
    {
        foreach (var file in files.OrderBy(path => path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (!IsModJar(name))
                continue;
            if (IsLink(file))
            {
                warnings.Add($"Prism mod '{name}' is a symbolic link and was omitted.");
                continue;
            }

            var disabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            var baseName = disabled ? name[..^".disabled".Length] : name;
            index.TryGetValue(name, out var entry);
            entry ??= index.GetValueOrDefault(baseName);

            var reason = disabled ? "disabled in the Prism launcher (.jar.disabled)" : null;
            if (entry is null)
            {
                AddExisting(
                    items, seen, file, BackupContentClass.LocalContent,
                    Combine(reason, "not indexed by the launcher; bundled as local content"));
                continue;
            }

            if (entry.Error is not null)
            {
                AddExisting(
                    items, seen, file, BackupContentClass.LocalContent,
                    Combine(reason, "the launcher index entry is malformed; bundled as local content"));
                continue;
            }

            if (entry.Algorithm is null || entry.Digest is null)
            {
                AddExisting(
                    items, seen, file, BackupContentClass.LocalContent,
                    Combine(reason, "the launcher index entry publishes no digest"));
                continue;
            }

            var (actual, sha256) = await HashAsync(file, entry.Algorithm, ct)
                .ConfigureAwait(false);
            if (!string.Equals(actual, entry.Digest, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add(
                    $"Prism mod '{name}' was modified after the launcher installed it "
                    + $"(expected {Prefix(entry.Digest)}, actual {Prefix(actual)}).");
                AddExisting(
                    items, seen, file, BackupContentClass.LocalContent,
                    Combine(reason, "content differs from the launcher's recorded digest"));
                continue;
            }

            var locator = entry.Url ?? entry.Modrinth();
            if (string.IsNullOrWhiteSpace(locator))
            {
                AddExisting(
                    items, seen, file, BackupContentClass.LocalContent,
                    Combine(reason, "the launcher index entry has no download locator"));
                continue;
            }

            if (!seen.Add(file))
                continue;
            items.Add(new BackupItem(
                file,
                BackupContentClass.RemoteContent,
                reason,
                new BackupRemoteArtifact(locator, sha256)));
        }
    }

    private IReadOnlyList<string> DiscoverPrismInstances()
    {
        if (_prismInstances is not null)
        {
            var full = Path.GetFullPath(_prismInstances);
            if (IsPrismInstance(full))
                return IsLink(full) ? [] : [full];
            var root = Directory.Exists(Path.Combine(full, "instances"))
                ? Path.Combine(full, "instances")
                : full;
            return EnumeratePrismInstances(root);
        }

        var discovered = new List<string>();
        var seen = new HashSet<string>(PathComparison);
        foreach (var root in StandardPrismRoots())
        {
            if (discovered.Count >= PrismInstanceLimit)
                break;
            foreach (var instance in EnumeratePrismInstances(
                         root, PrismInstanceLimit - discovered.Count))
            {
                if (seen.Add(instance))
                    discovered.Add(instance);
            }
        }
        return discovered;
    }

    private static IReadOnlyList<string> EnumeratePrismInstances(string root, int limit = PrismInstanceLimit)
    {
        if (limit <= 0 || !Directory.Exists(root) || IsLink(root))
            return [];

        string[] directories;
        try
        {
            directories = Directory.GetDirectories(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var instances = new List<string>();
        foreach (var directory in directories.OrderBy(path => path, StringComparer.Ordinal))
        {
            if (instances.Count >= limit)
                break;
            if (IsLink(directory) || !IsPrismInstance(directory))
                continue;
            instances.Add(Path.GetFullPath(directory));
        }
        return instances;
    }

    private static bool IsPrismInstance(string directory) =>
        Directory.Exists(directory)
        && File.Exists(Path.Combine(directory, "instance.cfg"))
        && File.Exists(Path.Combine(directory, "mmc-pack.json"));

    private IEnumerable<string> StandardPrismRoots()
    {
        var dataDirectories = new List<string>();
        var xdg = _environment("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg))
            dataDirectories.Add(xdg);

        var home = _environment("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            dataDirectories.Add(Path.Combine(home, ".local", "share"));
            dataDirectories.Add(Path.Combine(
                home, ".var", "app", "org.prismlauncher.PrismLauncher", "data"));
        }

        var appData = _environment("APPDATA");
        if (!string.IsNullOrWhiteSpace(appData) && Path.IsPathFullyQualified(appData))
            dataDirectories.Add(appData);

        foreach (var directory in dataDirectories.Distinct(PathComparison))
            foreach (var launcher in PrismLaunchers)
                yield return Path.Combine(directory, launcher, "instances");
    }

    private static string PrismGameDirectory(string instance)
    {
        string? configured = null;
        var overrideDirectory = false;
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(instance, "instance.cfg")))
            {
                var trimmed = line.Trim();
                var equals = trimmed.IndexOf('=');
                if (equals <= 0)
                    continue;
                var key = trimmed[..equals].Trim();
                var value = trimmed[(equals + 1)..].Trim().Trim('"');
                if (string.Equals(key, "OverrideGameDir", StringComparison.OrdinalIgnoreCase))
                    overrideDirectory = bool.TryParse(value, out var parsed) && parsed;
                else if (string.Equals(key, "GameDir", StringComparison.OrdinalIgnoreCase))
                    configured = value;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        if (overrideDirectory && !string.IsNullOrWhiteSpace(configured))
        {
            try
            {
                var full = Path.IsPathFullyQualified(configured)
                    ? Path.GetFullPath(configured)
                    : Path.GetFullPath(Path.Combine(instance, configured));
                if (PathSafety.IsWithin(instance, full) && Directory.Exists(full))
                    return full;
            }
            catch (Exception exception) when (exception is ArgumentException
                                                  or IOException
                                                  or UnauthorizedAccessException
                                                  or NotSupportedException)
            {
            }
        }

        var dotted = Path.Combine(instance, ".minecraft");
        if (Directory.Exists(dotted))
            return dotted;
        var plain = Path.Combine(instance, "minecraft");
        return Directory.Exists(plain) ? plain : dotted;
    }

    private static string PrismDisplayName(string instance)
    {
        try
        {
            var config = Path.Combine(instance, "instance.cfg");
            foreach (var line in File.ReadLines(config))
            {
                var trimmed = line.Trim();
                var equals = trimmed.IndexOf('=');
                if (equals <= 0
                    || !string.Equals(
                        trimmed[..equals].Trim(), "name", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = trimmed[(equals + 1)..].Trim().Trim('"').Trim('\'');
                if (value.Length > 0)
                    return value;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        return Path.GetFileName(instance);
    }

    private static Dictionary<string, PrismIndexEntry> ReadIndexes(
        IEnumerable<string> indexRoots,
        List<string> warnings)
    {
        var merged = new Dictionary<string, PrismIndexEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in indexRoots.Distinct(PathComparison))
        {
            foreach (var (name, entry) in ReadIndex(root, warnings))
            {
                if (!merged.TryAdd(name, entry))
                {
                    warnings.Add(
                        $"Two Prism index entries name '{name}'; the first one was used.");
                }
            }
        }
        return merged;
    }

    private static Dictionary<string, PrismIndexEntry> ReadIndex(string indexRoot, List<string> warnings)
    {
        var entries = new Dictionary<string, PrismIndexEntry>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(indexRoot) || IsLink(indexRoot))
            return entries;

        string[] files;
        try
        {
            files = Directory.GetFiles(indexRoot, "*.pw.toml");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"The Prism index could not be read: {exception.Message}");
            return entries;
        }

        foreach (var file in files.OrderBy(path => path, StringComparer.Ordinal))
        {
            var entry = ParseIndexEntry(file, warnings);
            if (entry is null)
                continue;
            if (!entries.TryAdd(entry.FileName, entry))
            {
                warnings.Add(
                    $"Two Prism index entries name '{entry.FileName}'; the first one was used.");
            }
        }
        return entries;
    }

    private static PrismIndexEntry? ParseIndexEntry(string path, List<string> warnings)
    {
        string? fileName = null;
        string? url = null;
        string? digest = null;
        string? algorithm = null;
        string? modId = null;
        string? version = null;
        var section = string.Empty;

        try
        {
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                if (line[0] == '[')
                {
                    var close = line.IndexOf(']');
                    if (close < 0)
                        return Malformed(path, warnings, fileName, "unterminated section header");
                    section = SectionName(line[1..close]);
                    continue;
                }

                var equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                var key = line[..equals].Trim().Trim('"').Trim('\'').ToLowerInvariant();
                if (!TryTomlValue(line[(equals + 1)..], out var value))
                {
                    if (key is "filename" or "url" or "hash" or "hash-format" or "mod-id" or "version")
                        return Malformed(path, warnings, fileName, $"unreadable value for '{key}'");
                    continue;
                }

                switch (section)
                {
                    case "":
                        if (key == "filename")
                            fileName = value;
                        break;
                    case "download":
                        if (key == "url")
                            url = value;
                        else if (key == "hash")
                            digest = value;
                        else if (key == "hash-format")
                            algorithm = value;
                        break;
                    case "update.modrinth":
                        if (key == "mod-id")
                            modId = value;
                        else if (key == "version")
                            version = value;
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add(
                $"Prism index '{Path.GetFileName(path)}' could not be read: {exception.Message}");
            return null;
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            warnings.Add(
                $"Prism index '{Path.GetFileName(path)}' names no filename; the entry was ignored.");
            return null;
        }

        if (string.IsNullOrWhiteSpace(digest))
            return Malformed(path, warnings, fileName, "entry publishes no digest");

        if (string.IsNullOrWhiteSpace(algorithm))
            algorithm = InferAlgorithm(digest);
        if (algorithm is null || !ValidDigest(algorithm, digest))
            return Malformed(path, warnings, fileName, "entry publishes an unreadable digest");

        var locator = TryHttps(url);
        return new PrismIndexEntry(
            fileName,
            locator,
            digest.ToLowerInvariant(),
            algorithm,
            modId,
            version,
            Error: null);
    }

    private static PrismIndexEntry? Malformed(
        string path,
        List<string> warnings,
        string? fileName,
        string reason)
    {
        warnings.Add($"Prism index '{Path.GetFileName(path)}' is malformed: {reason}.");
        return string.IsNullOrWhiteSpace(fileName)
            ? null
            : new PrismIndexEntry(
                fileName, null, null, null, null, null, reason);
    }

    private static string SectionName(string text) => string.Join(
        '.',
        text.Split('.')
            .Select(part => part.Trim().Trim('"').Trim('\'').ToLowerInvariant())
            .Where(part => part.Length > 0));

    private static bool TryTomlValue(string raw, out string value)
    {
        value = string.Empty;
        var text = raw.Trim();
        if (text.Length == 0)
            return false;

        if (text[0] == '"')
        {
            var builder = new System.Text.StringBuilder(text.Length);
            for (var index = 1; index < text.Length; index++)
            {
                var character = text[index];
                if (character == '\\')
                {
                    if (++index >= text.Length)
                        return false;
                    builder.Append(text[index] switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        '"' => '"',
                        '\\' => '\\',
                        var other => other,
                    });
                }
                else if (character == '"')
                {
                    value = builder.ToString();
                    return true;
                }
                else
                {
                    builder.Append(character);
                }
            }
            return false;
        }

        if (text[0] == '\'')
        {
            var close = text.IndexOf('\'', 1);
            if (close < 0)
                return false;
            value = text[1..close];
            return true;
        }

        var comment = text.IndexOf(" #", StringComparison.Ordinal);
        value = (comment >= 0 ? text[..comment] : text).Trim();
        return value.Length > 0;
    }

    private static string? TryHttps(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }
        return uri.AbsoluteUri;
    }

    private static bool TryPromise(string promise, out string algorithm, out string digest)
    {
        algorithm = string.Empty;
        digest = string.Empty;
        if (string.IsNullOrWhiteSpace(promise))
            return false;
        var colon = promise.IndexOf(':');
        if (colon <= 0 || colon == promise.Length - 1)
            return false;
        algorithm = promise[..colon].ToLowerInvariant();
        digest = promise[(colon + 1)..].Trim().ToLowerInvariant();
        return ValidDigest(algorithm, digest);
    }

    private static string? InferAlgorithm(string digest) => digest.Length switch
    {
        128 => "sha512",
        64 => "sha256",
        40 => "sha1",
        _ => null,
    };

    private static bool ValidDigest(string algorithm, string digest)
    {
        var expected = algorithm switch
        {
            "sha512" => 128,
            "sha256" => 64,
            "sha1" => 40,
            _ => 0,
        };
        return expected > 0 && digest.Length == expected && digest.All(Uri.IsHexDigit);
    }

    private static bool TrySha256(IReadOnlyDictionary<string, string> hashes, out string sha256)
    {
        foreach (var (name, value) in hashes)
        {
            if (string.Equals(name, "sha256", StringComparison.OrdinalIgnoreCase)
                && ValidDigest("sha256", value))
            {
                sha256 = value.ToLowerInvariant();
                return true;
            }
        }
        sha256 = string.Empty;
        return false;
    }

    private static async Task<(string Promise, string Sha256)> HashAsync(
        string path,
        string algorithm,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 128 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var promise = IncrementalHash.CreateHash(HashName(algorithm));
        using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
            {
                promise.AppendData(buffer, 0, read);
                sha256.AppendData(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
        return (
            Convert.ToHexStringLower(promise.GetHashAndReset()),
            Convert.ToHexStringLower(sha256.GetHashAndReset()));
    }

    private static HashAlgorithmName HashName(string algorithm) => algorithm switch
    {
        "sha512" => HashAlgorithmName.SHA512,
        "sha1" => HashAlgorithmName.SHA1,
        _ => HashAlgorithmName.SHA256,
    };

    private static string Locator(ModGenerationItem item) =>
        $"{item.Provider}:{item.ProjectId}:{item.FileId}";

    private static void AddExisting(
        List<BackupItem> items,
        HashSet<string> seen,
        string path,
        BackupContentClass contentClass,
        List<string>? warnings = null)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
            return;
        if (IsLink(path))
        {
            warnings?.Add($"'{path}' is a symbolic link and was omitted from the backup.");
            return;
        }

        var full = Path.GetFullPath(path);
        if (!seen.Add(full))
            return;
        items.Add(new BackupItem(full, contentClass));
    }

    private static void AddExisting(
        List<BackupItem> items,
        HashSet<string> seen,
        string path,
        BackupContentClass contentClass,
        string? reason)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
            return;
        if (IsLink(path))
            return;
        var full = Path.GetFullPath(path);
        if (!seen.Add(full))
            return;
        items.Add(new BackupItem(full, contentClass, reason));
    }

    private static bool IsModJar(string name) =>
        name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);

    private static bool IsLink(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Combine(string? first, string second) =>
        string.IsNullOrWhiteSpace(first) ? second : first + "; " + second;

    private static string Prefix(string digest) =>
        digest[..Math.Min(12, digest.Length)] + "…";

    private static string SafeId(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(
                char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'
                    ? character
                    : '-');
        }

        var slug = builder.ToString().Trim('.', '-');
        if (slug.Length == 0)
            slug = "instance";
        if (slug.Length > 64)
            slug = slug[..64].TrimEnd('.', '-');
        return slug;
    }

    private static string Slug(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        var separator = false;
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
                separator = false;
            }
            else if (builder.Length > 0 && !separator)
            {
                builder.Append('-');
                separator = true;
            }
        }
        var slug = builder.ToString().Trim('-');
        return slug.Length == 0 ? "instance" : slug[..Math.Min(slug.Length, 56)];
    }

    private static string UniqueId(HashSet<string> ids, string candidate)
    {
        var id = candidate;
        var suffix = 2;
        while (!ids.Add(id))
        {
            var suffixText = "-" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stem = candidate.Length + suffixText.Length > 64
                ? candidate[..(64 - suffixText.Length)]
                : candidate;
            id = stem + suffixText;
            suffix++;
        }
        return id;
    }

    private sealed record PrismIndexEntry(
        string FileName,
        string? Url,
        string? Digest,
        string? Algorithm,
        string? ModId,
        string? Version,
        string? Error)
    {
        public string? Modrinth() => string.IsNullOrWhiteSpace(ModId) || string.IsNullOrWhiteSpace(Version)
            ? null
            : $"modrinth:{ModId}:{Version}";
    }
}
