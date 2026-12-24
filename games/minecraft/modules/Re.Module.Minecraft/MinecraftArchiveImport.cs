using System.IO.Compression;
using Re.Abi;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>The single archive formats a desktop “import” gesture can create an instance from.</summary>
internal enum MinecraftArchiveFormat
{
    Unknown,
    Modrinth,
    CurseForge,
    Prism,
}

/// <summary>What an archive is, and whether it wraps everything in one nested root folder.</summary>
internal sealed record MinecraftArchiveDetection(
    MinecraftArchiveFormat Format,
    string? NestedRoot = null);

/// <summary>Creates one fresh named Minecraft instance from a local archive: a Modrinth
/// <c>.mrpack</c>, a CurseForge pack zip, or a Prism/MultiMC instance export (including a nested
/// root folder). It never imports into an existing instance and rolls back everything it created
/// when an import fails part-way.</summary>
internal sealed class MinecraftArchiveImporter(
    Func<IStore> store,
    MinecraftPlugin minecraft,
    IReconciliationWorkflow? reconciliation,
    KernelWorkspace? workspace,
    InstanceIconStore? icons = null,
    ModrinthPackBrowser? browser = null,
    string? packCache = null,
    MinecraftContentDeployment? deployment = null,
    CurseForgePackBrowser? curseForgeBrowser = null,
    MinecraftPackLifecycle? lifecycle = null,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null)
{
    private const int MaxArchiveEntries = 65_536;
    private const int MaxPackEntries = 8_192;
    private const long MaxPackEntryBytes = 256L << 20;
    private const long MaxPackTotalBytes = 1L << 30;
    private const long MaxPackArchiveBytes = 8L << 30;

    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(workspace?.Root ?? ".", ".rook-minecraft-scratch")
        : Path.GetFullPath(scratchDirectory);

    /// <summary>Imports a local Modrinth, CurseForge or Prism/MultiMC archive as one new instance.
    /// The caller has already validated the target kind; a non-empty name is required and an
    /// existing instance with the same identity is refused rather than overwritten.</summary>
    public async Task<MinecraftInstance> ImportAsync(
        string name,
        string importPath,
        bool allowDownload,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(importPath);
        var displayName = name.Trim();
        if (!Path.IsPathFullyQualified(importPath))
        {
            throw Refuse(
                $"The archive path '{importPath}' must be an exact absolute local file path.");
        }
        var source = Path.GetFullPath(importPath);
        if (!File.Exists(source) || Directory.Exists(source))
            throw Refuse($"The archive '{source}' does not exist or is not a regular file.");
        var extension = Path.GetExtension(source);
        if (!string.Equals(extension, ".mrpack", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
        {
            throw Refuse(
                $"Unsupported archive '{Path.GetFileName(source)}'; choose a Modrinth .mrpack, "
                + "a CurseForge .zip or a Prism / MultiMC .zip.");
        }

        var stateStore = store();
        var registry = new MinecraftInstanceRegistry(stateStore);
        var id = MinecraftInstanceRules.CreateId(displayName, nameof(name));
        await EnsureNoExistingAsync(stateStore, registry, displayName, id, ct).ConfigureAwait(false);
        if (workspace is not null)
        {
            var storageRoot = PathSafety.CombineWithin(
                workspace.World, $"eco.minecraft/instance/{id}");
            if (Directory.Exists(storageRoot) || File.Exists(storageRoot))
            {
                throw Refuse(
                    $"A Minecraft storage folder already exists for '{id}'; import the archive "
                    + "under a different name instead of overwriting it.");
            }
        }

        MinecraftStagedInput staged;
        try
        {
            staged = await MinecraftStagedInput.StageAsync(
                source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            throw Refuse(
                $"The archive '{Path.GetFileName(source)}' could not be read: {exception.Message}");
        }

        using (staged)
        {
            var detection = await DetectAsync(staged.Path, ct).ConfigureAwait(false);
            if (detection.Format == MinecraftArchiveFormat.Prism)
                return await ImportPrismAsync(registry, stateStore, staged.Path, displayName, ct)
                    .ConfigureAwait(false);
            return await ImportPackAsync(
                stateStore, staged.Path, displayName, id, detection, allowDownload, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task EnsureNoExistingAsync(
        IStore stateStore,
        MinecraftInstanceRegistry registry,
        string displayName,
        string id,
        CancellationToken ct)
    {
        MinecraftInstance? existing = null;
        try
        {
            existing = await registry.GetAsync(displayName, ct).ConfigureAwait(false);
        }
        catch (MinecraftInstanceAmbiguousException exception)
        {
            throw Refuse(
                $"'{displayName}' matches more than one existing instance; choose a different name "
                + $"for the import ({exception.Message}).");
        }
        catch (ArgumentException)
        {
            // A purely non-ASCII name cannot canonicalize to a slug; its hashed id is still checked.
        }
        if (existing is null)
        {
            existing = await stateStore.GetAsync<MinecraftInstance>(
                new EntityRef(MinecraftInstance.ComponentId, id), ct).ConfigureAwait(false);
        }
        if (existing is not null)
        {
            throw Refuse(
                $"Minecraft instance '{existing.Id}' already exists; import the archive under a "
                + "new name instead of overwriting it.");
        }
    }

    private async Task<MinecraftInstance> ImportPrismAsync(
        MinecraftInstanceRegistry registry,
        IStore stateStore,
        string stagedPath,
        string displayName,
        CancellationToken ct)
    {
        if (workspace is null)
        {
            throw Refuse(
                "Importing a Prism or MultiMC instance archive needs a kernel workspace.");
        }
        var archive = new MinecraftInstanceArchive(registry, workspace.World, stateStore);
        try
        {
            var result = await archive.ImportAsync(
                stagedPath, displayName, replace: false, ct).ConfigureAwait(false);
            return result.Instance;
        }
        catch (MinecraftInstanceArchiveException exception)
        {
            throw Refuse(exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or PathSafetyException
            or ArchiveLimitException
            or System.Text.Json.JsonException)
        {
            throw Refuse(
                $"The instance archive could not be imported: {exception.Message}");
        }
    }

    private async Task<MinecraftInstance> ImportPackAsync(
        IStore stateStore,
        string stagedPath,
        string displayName,
        string instanceId,
        MinecraftArchiveDetection detection,
        bool allowDownload,
        CancellationToken ct)
    {
        var adapterPath = stagedPath;
        string? normalizedPath = null;
        string? digestPath = null;
        if (detection.NestedRoot is not null
            || detection.Format == MinecraftArchiveFormat.Modrinth
                && !stagedPath.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase))
        {
            normalizedPath = await NormalizePackAsync(stagedPath, detection, ct)
                .ConfigureAwait(false);
            adapterPath = normalizedPath;
            digestPath = stagedPath;
        }

        try
        {
            var adapter = CreatePackAdapter(stateStore);
            var input = new PackImportInput(
                stagedPath,
                displayName,
                AllowSources: allowDownload ? "all" : null,
                Replace: false,
                AllowUserData: true,
                Background: false);
            ProductCommandResult result;
            try
            {
                result = await adapter.ImportStagedAsync(
                    input, adapterPath, digestPath, ct).ConfigureAwait(false);
            }
            catch (PackResolutionException exception)
            {
                throw Refuse(exception.Message);
            }
            catch (PackCompatibilityException exception)
            {
                throw Refuse(exception.Message);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (exception is not GameTargetException)
            {
                throw Refuse(exception.Message);
            }

            if (!result.Succeeded)
            {
                var message = result.Error?.Message ?? "The archive import did not complete.";
                throw Refuse(message);
            }
            var imported = await stateStore.GetAsync<MinecraftInstance>(
                new EntityRef(MinecraftInstance.ComponentId, instanceId), ct).ConfigureAwait(false);
            if (imported is null)
            {
                throw Refuse(
                    $"The archive import reported success but instance '{instanceId}' was not "
                    + "recorded.");
            }
            return imported;
        }
        catch (OperationCanceledException)
        {
            await RollbackCreatedAsync(stateStore, instanceId).ConfigureAwait(false);
            throw;
        }
        catch (GameTargetException)
        {
            await RollbackCreatedAsync(stateStore, instanceId).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await RollbackCreatedAsync(stateStore, instanceId).ConfigureAwait(false);
            throw Refuse(exception.Message);
        }
        finally
        {
            if (normalizedPath is not null)
                SelectedFileStaging.TryDelete(normalizedPath);
        }
    }

    private PackOperationsAdapter CreatePackAdapter(IStore stateStore) =>
        new(
            new MinecraftInstanceRegistry(stateStore),
            reconciliation is null
                ? null
                : minecraft.PackRegistry(PackProductPlugin.InstanceFileProbe(workspace)),
            reconciliation,
            workspace,
            minecraft.CurseForgePackResolver(),
            minecraft.CreateModRegistry(stateStore),
            null,
            icons,
            browser,
            packCache,
            deployment,
            curseForgeBrowser,
            lifecycle,
            null,
            _scratchDirectory);

    private async Task RollbackCreatedAsync(IStore stateStore, string instanceId)
    {
        try
        {
            MinecraftInstance? instance = null;
            try
            {
                instance = await stateStore.GetAsync<MinecraftInstance>(
                    new EntityRef(MinecraftInstance.ComponentId, instanceId),
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }

            try
            {
                await new MinecraftInstanceRegistry(stateStore)
                    .DeleteAsync(instanceId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            icons?.Remove(instanceId);
            if (instance is not null)
            {
                if (deleteStorage is not null)
                {
                    try
                    {
                        await deleteStorage(instance, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                    }
                }
                else
                {
                    if (deployment is not null)
                    {
                        try
                        {
                            await deployment.ForgetAsync(instance, CancellationToken.None)
                                .ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                        }
                    }
                    if (workspace is not null)
                    {
                        try
                        {
                            await InstanceStorageDeletion.DeleteAsync(
                                workspace, instance, CancellationToken.None).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException)
                        {
                        }
                    }
                }
            }

            await CleanupDesiredStateAsync(stateStore, instanceId).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    private static async Task CleanupDesiredStateAsync(IStore stateStore, string instanceId)
    {
        try
        {
            await stateStore.DeleteAsync<MinecraftPackDesiredState>(
                new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        try
        {
            await stateStore.DeleteAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instanceId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        try
        {
            await stateStore.DeleteAsync<MinecraftManagedJavaState>(
                new EntityRef(MinecraftManagedJavaState.ComponentId, instanceId),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    private async Task<MinecraftArchiveDetection> DetectAsync(string archivePath, CancellationToken ct)
    {
        var extension = Path.GetExtension(archivePath);
        var isMrpack = string.Equals(extension, ".mrpack", StringComparison.OrdinalIgnoreCase);
        var isZip = string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase);
        if (!isMrpack && !isZip)
        {
            throw Refuse(
                $"Unsupported archive '{Path.GetFileName(archivePath)}'; choose a Modrinth .mrpack, "
                + "a CurseForge .zip or a Prism / MultiMC .zip.");
        }

        var entries = new List<(string Path, bool IsDirectory)>();
        try
        {
            await using var stream = new FileStream(
                archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            if (archive.Entries.Count > MaxArchiveEntries)
                throw Refuse($"The archive has more than {MaxArchiveEntries} entries.");
            foreach (var entry in archive.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (!PathSafety.TryRelative(entry.FullName, out var normalized))
                {
                    throw Refuse(
                        $"Archive entry '{entry.FullName}' is an unsafe path.");
                }
                entries.Add((normalized, entry.FullName.EndsWith('/')));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (GameTargetException)
        {
            throw;
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw Refuse(
                $"The archive '{Path.GetFileName(archivePath)}' could not be read as a zip archive: "
                + exception.Message);
        }

        return isMrpack ? DetectModrinth(entries) : DetectZip(entries);
    }

    private static MinecraftArchiveDetection DetectModrinth(
        IReadOnlyList<(string Path, bool IsDirectory)> entries)
    {
        var markers = new[] { "modrinth.index.json" };
        if (HasRootFile(entries, markers))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.Modrinth);
        var wrapper = FindNestedRoot(entries, markers);
        return new MinecraftArchiveDetection(MinecraftArchiveFormat.Modrinth, wrapper);
    }

    private static MinecraftArchiveDetection DetectZip(
        IReadOnlyList<(string Path, bool IsDirectory)> entries)
    {
        var prism = new[] { "mmc-pack.json", "instance.cfg" };
        var modrinth = new[] { "modrinth.index.json" };
        var curseForge = new[] { "manifest.json" };
        if (HasRootFile(entries, prism))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.Prism);
        if (HasRootFile(entries, modrinth))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.Modrinth);
        if (HasRootFile(entries, curseForge))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.CurseForge);

        var markers = new[] { "mmc-pack.json", "instance.cfg", "modrinth.index.json", "manifest.json" };
        var wrapper = FindNestedRoot(entries, markers);
        if (wrapper is null)
        {
            throw Refuse(
                "The archive is not a recognized Minecraft pack or instance. Supported formats: "
                + "Modrinth .mrpack, CurseForge .zip, and Prism / MultiMC instance exports.");
        }
        var prefix = wrapper + "/";
        var files = entries
            .Where(entry => !entry.IsDirectory)
            .Select(entry => entry.Path)
            .ToHashSet(StringComparer.Ordinal);
        if (files.Contains(prefix + "mmc-pack.json") || files.Contains(prefix + "instance.cfg"))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.Prism, wrapper);
        if (files.Contains(prefix + "modrinth.index.json"))
            return new MinecraftArchiveDetection(MinecraftArchiveFormat.Modrinth, wrapper);
        return new MinecraftArchiveDetection(MinecraftArchiveFormat.CurseForge, wrapper);
    }

    private static bool HasRootFile(
        IReadOnlyList<(string Path, bool IsDirectory)> entries,
        IReadOnlyList<string> markers) =>
        entries.Any(entry => !entry.IsDirectory && markers.Contains(entry.Path, StringComparer.Ordinal));

    private static string? FindNestedRoot(
        IReadOnlyList<(string Path, bool IsDirectory)> entries,
        IReadOnlyList<string> markers)
    {
        string? wrapper = null;
        foreach (var (path, isDirectory) in entries)
        {
            if (isDirectory)
                continue;
            var slash = path.IndexOf('/');
            if (slash <= 0 || slash == path.Length - 1)
                continue;
            if (!markers.Contains(path[(slash + 1)..], StringComparer.Ordinal))
                continue;
            var candidate = path[..slash];
            if (wrapper is not null && !string.Equals(wrapper, candidate, StringComparison.Ordinal))
            {
                throw Refuse(
                    "The archive has more than one nested root folder; pack and instance archives "
                    + "must keep one unambiguous root.");
            }
            wrapper = candidate;
        }
        if (wrapper is null)
            return null;
        foreach (var (path, _) in entries)
        {
            if (!string.Equals(path, wrapper, StringComparison.Ordinal)
                && !path.StartsWith(wrapper + "/", StringComparison.Ordinal))
            {
                throw Refuse(
                    "The archive mixes entries at its root with a nested root folder; re-archive "
                    + "it with one root and try again.");
            }
        }
        return wrapper;
    }

    private async Task<string> NormalizePackAsync(
        string stagedPath,
        MinecraftArchiveDetection detection,
        CancellationToken ct)
    {
        var archiveInfo = new FileInfo(stagedPath);
        if (archiveInfo.Length > MaxPackArchiveBytes)
        {
            throw Refuse(
                $"The archive exceeds the {MaxPackArchiveBytes}-byte size limit.");
        }
        Directory.CreateDirectory(_scratchDirectory);
        var extension = detection.Format == MinecraftArchiveFormat.Modrinth ? ".mrpack" : ".zip";
        var target = Path.Combine(
            _scratchDirectory, $"import-{Guid.NewGuid():N}{extension}");
        try
        {
            await using var inputStream = new FileStream(
                stagedPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var outputStream = new FileStream(
                target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.Asynchronous);
            using (var source = new ZipArchive(inputStream, ZipArchiveMode.Read, leaveOpen: true))
            using (var destination = new ZipArchive(
                outputStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var prefix = detection.NestedRoot;
                var count = 0;
                long total = 0;
                foreach (var entry in source.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!PathSafety.TryRelative(entry.FullName, out var normalized))
                    {
                        throw Refuse(
                            $"Archive entry '{entry.FullName}' is an unsafe path.");
                    }
                    string relative;
                    if (string.IsNullOrEmpty(prefix))
                    {
                        relative = normalized;
                    }
                    else if (string.Equals(normalized, prefix, StringComparison.Ordinal))
                    {
                        if (entry.FullName.EndsWith('/'))
                            continue;
                        throw Refuse(
                            "The archive mixes entries at its root with a nested root folder.");
                    }
                    else if (normalized.StartsWith(prefix + "/", StringComparison.Ordinal))
                    {
                        relative = normalized[(prefix.Length + 1)..];
                    }
                    else
                    {
                        throw Refuse(
                            "The archive mixes entries at its root with a nested root folder.");
                    }
                    if (relative.Length == 0)
                        continue;
                    if (IsLinkEntry(entry))
                    {
                        throw Refuse(
                            $"Archive entry '{entry.FullName}' is a symbolic link or special file.");
                    }
                    if (++count > MaxPackEntries)
                    {
                        throw Refuse(
                            $"The archive has more than {MaxPackEntries} entries.");
                    }
                    if (entry.FullName.EndsWith('/'))
                    {
                        destination.CreateEntry(relative + "/");
                        continue;
                    }
                    if (entry.Length > MaxPackEntryBytes)
                    {
                        throw Refuse(
                            $"Archive entry '{entry.FullName}' exceeds the "
                            + $"{MaxPackEntryBytes}-byte limit.");
                    }
                    total = checked(total + entry.Length);
                    if (total > MaxPackTotalBytes)
                    {
                        throw Refuse(
                            $"The archive expands beyond the {MaxPackTotalBytes}-byte total limit.");
                    }
                    var outputEntry = destination.CreateEntry(relative, CompressionLevel.Optimal);
                    await using var sourceStream = await entry.OpenAsync(ct).ConfigureAwait(false);
                    await using var destinationStream = outputEntry.Open();
                    var copied = 0L;
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await sourceStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        copied += read;
                        if (copied > entry.Length || copied > MaxPackEntryBytes)
                        {
                            throw Refuse(
                                $"Archive entry '{entry.FullName}' expanded beyond its declared "
                                + "size.");
                        }
                        await destinationStream.WriteAsync(
                            buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    }
                    if (copied != entry.Length)
                    {
                        throw Refuse(
                            $"Archive entry '{entry.FullName}' changed size while it was read.");
                    }
                }
            }
            await outputStream.FlushAsync(ct).ConfigureAwait(false);
            return target;
        }
        catch
        {
            SelectedFileStaging.TryDelete(target);
            throw;
        }
    }

    private static bool IsLinkEntry(ZipArchiveEntry entry)
    {
        var unixKind = (entry.ExternalAttributes >> 16) & 0xF000;
        var dos = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
        return unixKind is not (0 or 0x4000 or 0x8000)
            || dos.HasFlag(FileAttributes.ReparsePoint)
            || unixKind == 0x4000 && !entry.FullName.EndsWith('/')
            || unixKind == 0x8000 && entry.FullName.EndsWith('/');
    }

    private static GameTargetException Refuse(string message) =>
        new(GameTargetErrorCodes.CreateFailed, message);
}
