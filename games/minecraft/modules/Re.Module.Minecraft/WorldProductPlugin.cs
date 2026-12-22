using System.Globalization;
using System.Text.RegularExpressions;
using Re.Abi;
using Re.Vocab.Core;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Worlds;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;

namespace Re.Module.Minecraft;

/// <summary>World operations backed by one instance registry and the kernel workspace. Every path
/// is derived from the instance's durable storage root, never from a caller-supplied absolute path,
/// and a backup default lands under the launcher's data directory.</summary>
internal sealed class WorldProductPlugin(
    KernelWorkspace? workspace,
    string dataDirectory,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.world");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IWorldOperations>(_ =>
            new WorldOperationsAdapter(Store(), workspace, dataDirectory, selectedFiles, scratchDirectory));
        builder.Export<IWorldListing>(_ => new WorldListing(Store(), workspace));
        builder.AddCommandsFromAssembly(
            typeof(WorldProductPlugin).Assembly, typeof(IWorldOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft world store is not active.");
}

/// <summary>Read-only world candidates for the <c>world</c> argument.</summary>
public interface IWorldListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(string? instance, CancellationToken ct);
}

/// <summary>Completes a world name from the selected or sibling instance's saves directory.</summary>
public sealed class WorldCompleter(IWorldListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var instance = request.SiblingValues.GetValueOrDefault("instance") as string;
        var worlds = await listing.ListAsync(instance, ct).ConfigureAwait(false);
        return
        [
            .. worlds.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}

internal sealed class WorldListing(IStore store, KernelWorkspace? workspace) : IWorldListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(
        string? instance,
        CancellationToken ct)
    {
        if (workspace is null)
            return [];
        var registry = new MinecraftInstanceRegistry(store);
        var resolved = instance is null
            ? await registry.SelectedAsync(ct).ConfigureAwait(false)
            : await registry.GetAsync(instance, ct).ConfigureAwait(false);
        if (resolved is null)
            return [];
        var root = PathSafety.CombineWithin(workspace.World, resolved.StorageRoot);
        return MinecraftWorlds.List(Path.Combine(root, "saves"), includeSize: false)
            .Select(world => new CompletionCandidate(
                world.Name,
                $"{world.DisplayName} — {world.Level?.VersionName ?? "unknown version"}"))
            .ToArray();
    }
}

internal sealed class WorldOperationsAdapter(
    IStore store,
    KernelWorkspace? workspace,
    string dataDirectory,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IWorldOperations
{
    private readonly MinecraftInstanceRegistry _instances = new(store);
    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(dataDirectory, "tmp")
        : Path.GetFullPath(scratchDirectory);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("world.list", WorldListInput value) => await ListAsync(value, ct),
                ("world.show", WorldShowInput value) => await ShowAsync(value, ct),
                ("world.export", WorldExportInput value) => await ExportAsync(value, ct),
                ("world.backup", WorldBackupInput value) => await BackupAsync(value, ct),
                ("world.backups", WorldBackupsInput value) => await BackupsAsync(value, ct),
                ("world.import", WorldImportInput value) => await ImportAsync(value, ct),
                ("world.restore", WorldRestoreInput value) => await RestoreAsync(value, ct),
                ("world.delete", WorldDeleteInput value) => await DeleteAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"World operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (WorldArchiveException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (PathSafetyException exception)
        {
            return ProductCommandResult.Refusal("world.path", exception.Message);
        }
        catch (InvalidDataException exception)
        {
            return ProductCommandResult.Refusal("world.archive.invalid", exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        WorldListInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var worlds = MinecraftWorlds.List(saves);
        if (worlds.Count == 0)
        {
            return ProductCommandResult.Success("Worlds", "none")
                with { Payload = new MinecraftWorldList(instance.Id, []) };
        }

        var fields = worlds
            .Select(world => new ResultField(
                world.Name,
                $"{world.DisplayName}; {world.Level?.VersionName ?? "unknown"}; "
                + $"{Human(world.SizeBytes)}; {LastPlayed(world)}"
                + (world.ReadError is null ? string.Empty : $"; unreadable: {world.ReadError}")))
            .ToArray();
        var rows = worlds.Select(world => new[]
        {
            ProductPresentation.Cell(world.Name),
            ProductPresentation.Cell(world.DisplayName),
            ProductPresentation.Cell(world.Level?.VersionName ?? "unknown", Emphasis.Muted),
            ProductPresentation.Cell(Human(world.SizeBytes), Emphasis.Muted),
            ProductPresentation.Cell(LastPlayed(world), Emphasis.Muted),
            world.ReadError is null
                ? ProductPresentation.Cell("readable", Emphasis.Positive)
                : ProductPresentation.Cell("unreadable", Emphasis.Warning),
        });
        var view = ProductPresentation.Table(
            $"Worlds of {instance.Id}",
            ["Directory", "Name", "Version", "Size", "Last played", "Level.dat"],
            rows);
        return new RichProductResult(
            true, fields, view,
            new MinecraftWorldList(
                instance.Id,
                worlds.Select(world => View(world)).ToArray()));
    }

    private async Task<ProductCommandResult> ShowAsync(
        WorldShowInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var world = MinecraftWorlds.Find(saves, input.World)
            ?? throw new DirectoryNotFoundException(
                $"Instance '{instance.Id}' has no world '{input.World}'.");
        var fields = Detail(world);
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"World: {world.Name}", fields),
            View(world));
    }

    private async Task<ProductCommandResult> ExportAsync(
        WorldExportInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var world = MinecraftWorlds.Find(saves, input.World)
            ?? throw new DirectoryNotFoundException(
                $"Instance '{instance.Id}' has no world '{input.World}'.");
        var result = await ExportWorldAsync(world, input.File, ct);
        var fields = new[]
        {
            new ResultField("World", result.World),
            new ResultField("File", result.File),
            new ResultField("Files", result.Files.ToString()),
            new ResultField("Size", Human(result.Bytes)),
            new ResultField("Skipped links", result.SkippedLinks.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("World exported", fields),
            new MinecraftWorldArchiveView(
                instance.Id, result.World, result.File, result.Files, result.Bytes, result.SkippedLinks));
    }

    private const int DefaultBackupRetention = 10;

    private async Task<ProductCommandResult> BackupAsync(
        WorldBackupInput input,
        CancellationToken ct)
    {
        var keep = input.Keep ?? DefaultBackupRetention;
        if (keep < 1)
            return ProductCommandResult.Refusal(
                "world.backup.keep", "--keep must be at least 1.");
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var world = MinecraftWorlds.Find(saves, input.World)
            ?? throw new DirectoryNotFoundException(
                $"Instance '{instance.Id}' has no world '{input.World}'.");
        var result = input.Out is { Length: > 0 } given
            ? await ExportWorldAsync(world, given, ct)
            : await BackupConfinedAsync(instance, world, ct);
        var fields = new List<ResultField>
        {
            new("World", result.World),
            new("Backup", result.File),
            new("Files", result.Files.ToString()),
            new("Size", Human(result.Bytes)),
            new("Skipped links", result.SkippedLinks.ToString()),
        };
        // Retention applies only to the launcher-managed directory. An explicit --out path is the
        // caller's file and is never pruned.
        if (input.Out is not { Length: > 0 })
        {
            var (pruned, warning) = await PruneAsync(instance, world, keep, ct)
                .ConfigureAwait(false);
            if (pruned.Count > 0)
                fields.Add(new ResultField("Pruned", string.Join(", ", pruned)));
            if (warning is not null)
                fields.Add(new ResultField("Warning", $"Retention: {warning}"));
        }
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("World backed up", fields),
            new MinecraftWorldArchiveView(
                instance.Id, result.World, result.File, result.Files, result.Bytes, result.SkippedLinks));
    }

    private async Task<ProductCommandResult> BackupsAsync(
        WorldBackupsInput input,
        CancellationToken ct)
    {
        var (instance, _) = await ResolveAsync(input.Instance, ct);
        var directory = BackupDirectory(instance);
        if (!Directory.Exists(directory))
        {
            return new ProductCommandResult(
                true,
                [new ResultField("Backups", "none")],
                new MinecraftWorldBackupList(instance.Id, []));
        }
        var files = Directory.EnumerateFiles(directory, "*.zip")
            .Select(file => new FileInfo(file))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();
        if (files.Length == 0)
        {
            return new ProductCommandResult(
                true,
                [new ResultField("Backups", "none")],
                new MinecraftWorldBackupList(instance.Id, []));
        }
        var fields = files
            .Select(file => new ResultField(
                file.Name,
                $"{file.Length} bytes; {file.LastWriteTimeUtc:yyyy-MM-dd HH:mm} UTC"))
            .ToArray();
        var view = ProductPresentation.Table(
            $"World backups of {instance.Id}",
            ["File", "Size", "Written"],
            files.Select(file => new[]
            {
                ProductPresentation.Cell(file.Name),
                ProductPresentation.Cell(Human(file.Length), Emphasis.Muted),
                ProductPresentation.Cell($"{file.LastWriteTimeUtc:yyyy-MM-dd HH:mm} UTC", Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            view,
            new MinecraftWorldBackupList(
                instance.Id,
                files.Select(file => new MinecraftWorldBackupView(
                    file.Name, file.Length, file.LastWriteTimeUtc)).ToArray()));
    }

    private async Task<ProductCommandResult> ImportAsync(
        WorldImportInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var source = Path.GetFullPath(input.File);
        using var staged = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var result = await MinecraftWorlds.ImportAsync(
            staged.Path, saves, input.Name, ct, Path.GetFileName(source));
        result = result with { SourceArchive = source };
        var fields = new[]
        {
            new ResultField("World", result.Name),
            new ResultField("Instance", instance.Id),
            new ResultField("Source", result.SourceArchive),
            new ResultField("Path", result.Path),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("World imported", fields),
            new MinecraftWorldImportView(instance.Id, result.Name, result.SourceArchive, result.Path));
    }

    private async Task<ProductCommandResult> RestoreAsync(
        WorldRestoreInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        var archive = ResolveBackup(instance, input.Backup);
        var result = await MinecraftWorlds.ImportAsync(archive, saves, input.Name, ct);
        var fields = new[]
        {
            new ResultField("World", result.Name),
            new ResultField("Instance", instance.Id),
            new ResultField("Backup", result.SourceArchive),
            new ResultField("Path", result.Path),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("World restored", fields),
            new MinecraftWorldImportView(instance.Id, result.Name, result.SourceArchive, result.Path));
    }

    private async Task<ProductCommandResult> DeleteAsync(
        WorldDeleteInput input,
        CancellationToken ct)
    {
        var (instance, saves) = await ResolveAsync(input.Instance, ct);
        if (MinecraftWorlds.Find(saves, input.World) is null)
            throw new DirectoryNotFoundException(
                $"Instance '{instance.Id}' has no world '{input.World}'.");
        if (!input.Confirmed)
        {
            var message =
                $"Deleting world '{input.World}' is permanent; re-run with --yes to proceed.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", "minecraft.world.delete-consent"),
                    new ResultField("Error", message)],
                new MinecraftWorldDeleteView(instance.Id, input.World, Deleted: false))
            {
                Error = new ProductError("minecraft.world.delete-consent", message),
            };
        }
        MinecraftWorlds.Delete(saves, input.World);
        return new ProductCommandResult(
            true,
            [new ResultField("Deleted", input.World)],
            new MinecraftWorldDeleteView(instance.Id, input.World, Deleted: true));
    }

    private async Task<(MinecraftInstance Instance, string Saves)> ResolveAsync(
        string? requested,
        CancellationToken ct)
    {
        if (workspace is null)
            throw new InvalidOperationException("World operations need a kernel workspace.");
        var instance = requested is null
            ? await _instances.SelectedAsync(ct).ConfigureAwait(false)
            : await _instances.GetAsync(requested, ct).ConfigureAwait(false);
        if (instance is null)
        {
            throw new InvalidOperationException(
                requested is null
                    ? "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE."
                    : $"Minecraft instance '{requested}' does not exist.");
        }
        var root = PathSafety.CombineWithin(workspace.World, instance.StorageRoot);
        return (instance, Path.Combine(root, "saves"));
    }

    /// <summary>The launcher-owned prefix of a default backup relative to the data directory. Every
    /// segment below the data directory, including the instance directory, is walked without
    /// following a link, so a backup directory swapped for a symbolic link is refused.</summary>
    private async Task<WorldArchiveResult> ExportWorldAsync(
        MinecraftWorld world,
        string destination,
        CancellationToken ct)
    {
        var target = Path.GetFullPath(destination);
        if (_selectedFiles is null)
            return await MinecraftWorlds.ExportAsync(world, target, ct).ConfigureAwait(false);
        if (PathSafety.IsWithin(world.Path, target))
            throw new WorldArchiveException(
                "world.export.inside",
                $"'{target}' is inside world '{world.Name}'; export to a path outside the world directory.");
        if (File.Exists(target))
            throw new WorldArchiveException(
                "world.export.exists",
                $"'{target}' already exists; choose a new export path.");
        var staged = SelectedFileStaging.CreateExportPath(_scratchDirectory, ".zip");
        var result = await MinecraftWorlds.ExportAsync(world, staged, ct).ConfigureAwait(false);
        var exported = await SelectedFileStaging.ExportAsync(
            _selectedFiles, staged, target, replace: false, ct).ConfigureAwait(false);
        return result with { File = exported.Path };
    }

    private const string BackupFolder = "backups";

    private string BackupDirectory(MinecraftInstance instance) =>
        Path.Combine(dataDirectory, BackupFolder, instance.Id);

    /// <summary>Writes a default backup through <see cref="ConfinedFileSet"/>. The archive is
    /// produced in a scratch file outside the backup tree and published with a no-follow relative
    /// write; the scratch file never outlives the command.</summary>
    private async Task<WorldArchiveResult> BackupConfinedAsync(
        MinecraftInstance instance,
        MinecraftWorld world,
        CancellationToken ct)
    {
        var relative = UniqueBackupRelative(instance, world);
        Directory.CreateDirectory(_scratchDirectory);
        var temporary = Path.Combine(
            _scratchDirectory, $"rook-minecraft-backup-{Guid.NewGuid():N}.zip");
        try
        {
            var result = await MinecraftWorlds.ExportAsync(world, temporary, ct)
                .ConfigureAwait(false);
            using var set = new ConfinedFileSet(dataDirectory);
            await using (var staged = File.OpenRead(temporary))
            {
                await set.WriteAsync(relative, staged, mode: null, replace: false, ct: ct)
                    .ConfigureAwait(false);
            }
            await set.CommitAsync(ct).ConfigureAwait(false);
            return result with
            {
                File = Path.Combine(BackupDirectory(instance), Path.GetFileName(relative)),
            };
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
    }

    /// <summary>Picks a unique archive name for a default backup. The existence loop only chooses
    /// the preferred name; the confined commit still refuses to replace a file that appears after
    /// it, so two backups landing in the same second cannot overwrite one another.</summary>
    private string UniqueBackupRelative(MinecraftInstance instance, MinecraftWorld world)
    {
        var directory = BackupDirectory(instance);
        var stem = $"{world.Name}-{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        var name = stem + ".zip";
        for (var index = 1; File.Exists(Path.Combine(directory, name)); index++)
            name = $"{stem}-{index}.zip";
        return $"{BackupFolder}/{instance.Id}/{name}";
    }

    /// <summary>The only backup names retention may delete: the world's own name, a timestamp this
    /// command wrote, an optional collision index and the zip suffix. Anything else in the directory
    /// belongs to the person and is left alone.</summary>
    private static Regex BackupNamePattern(string world) => new(
        "^" + Regex.Escape(world) + @"-(\d{8}-\d{6})(?:-(\d+))?\.zip$",
        RegexOptions.CultureInvariant);

    /// <summary>Deletes the oldest launcher-managed backups beyond <paramref name="keep"/> through
    /// the same no-follow confined deletion used for writes. The just-committed backup is the newest
    /// by its timestamp and is never a prune candidate unless <paramref name="keep"/> is zero, which
    /// the command refuses.</summary>
    private async Task<(IReadOnlyList<string> Pruned, string? Warning)> PruneAsync(
        MinecraftInstance instance,
        MinecraftWorld world,
        int keep,
        CancellationToken ct)
    {
        var directory = BackupDirectory(instance);
        if (!Directory.Exists(directory))
            return ([], null);
        var pattern = BackupNamePattern(world.Name);
        var candidates = new List<(string Name, DateTime Stamp, int Index)>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.zip"))
        {
            var name = Path.GetFileName(file);
            var match = pattern.Match(name);
            if (!match.Success
                || !DateTime.TryParseExact(
                    match.Groups[1].Value,
                    "yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var stamp))
            {
                continue;
            }
            var index = match.Groups[2].Success
                && int.TryParse(
                    match.Groups[2].Value,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsed)
                ? parsed
                : 0;
            candidates.Add((name, stamp, index));
        }

        var prune = candidates
            .OrderByDescending(entry => entry.Stamp)
            .ThenByDescending(entry => entry.Index)
            .Skip(keep)
            .Select(entry => entry.Name)
            .ToArray();
        if (prune.Length == 0)
            return ([], null);
        try
        {
            using var set = new ConfinedFileSet(dataDirectory);
            foreach (var name in prune)
                set.Remove($"{BackupFolder}/{instance.Id}/{name}");
            await set.CommitAsync(ct).ConfigureAwait(false);
            return (prune, null);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PathSafetyException)
        {
            // The backup itself committed; a refused cleanup is a warning, not a failed backup.
            return ([], exception.Message);
        }
    }

    /// <summary>Resolves a restore argument to a file inside the instance's own backup directory.
    /// An absolute path is accepted only when it stays below that directory; a bare name is one
    /// component, exactly like every other caller-supplied name.</summary>
    private string ResolveBackup(MinecraftInstance instance, string backup)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backup);
        var directory = Path.GetFullPath(BackupDirectory(instance));
        string path;
        if (Path.IsPathRooted(backup)
            || backup.Contains(Path.DirectorySeparatorChar)
            || backup.Contains(Path.AltDirectorySeparatorChar))
        {
            path = Path.GetFullPath(backup);
            if (string.Equals(
                    Path.TrimEndingDirectorySeparator(path),
                    Path.TrimEndingDirectorySeparator(directory),
                    StringComparison.Ordinal)
                || !PathSafety.IsWithin(directory, path))
            {
                throw new WorldArchiveException(
                    "world.restore.outside",
                    $"'{backup}' is outside the instance's world backup directory '{directory}'.");
            }
        }
        else
        {
            PathSafety.FileStem(backup, 255);
            path = PathSafety.CombineWithin(directory, backup);
        }

        if (!File.Exists(path))
        {
            throw new WorldArchiveException(
                "world.restore.missing",
                $"Instance '{instance.Id}' has no world backup '{backup}'. "
                + "Run 'world backups' to list the backups it owns.");
        }
        return path;
    }

    private static IReadOnlyList<ResultField> Detail(MinecraftWorld world)
    {
        var fields = new List<ResultField>
        {
            new("Directory", world.Name),
            new("Name", world.DisplayName),
            new("Version", world.Level?.VersionName ?? "unknown"),
            new("Seed", world.Level?.Seed?.ToString() ?? "unknown"),
            new("Game mode", GameMode(world.Level?.GameType)),
            new("Difficulty", Difficulty(world.Level?.Difficulty)),
            new("Hardcore", world.Level?.Hardcore == true ? "yes" : "no"),
            new("Last played", LastPlayed(world)),
            new("Size", Human(world.SizeBytes)),
        };
        if (world.ReadError is not null)
            fields.Add(new ResultField("level.dat", $"unreadable: {world.ReadError}"));
        return fields;
    }

    private static MinecraftWorldView View(MinecraftWorld world) => new(
        world.Name,
        world.DisplayName,
        world.Level?.VersionName,
        world.Level?.Seed,
        world.Level?.GameType,
        world.Level?.Difficulty,
        world.Level?.Hardcore == true,
        world.Level?.LastPlayedMillis,
        world.SizeBytes,
        world.ReadError);

    private static string LastPlayed(MinecraftWorld world)
    {
        if (world.Level?.LastPlayedMillis is not { } millis)
            return "unknown";
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime
                .ToString("yyyy-MM-dd HH:mm");
        }
        catch (ArgumentOutOfRangeException)
        {
            return "unknown";
        }
    }

    private static string GameMode(int? type) => type switch
    {
        0 => "survival",
        1 => "creative",
        2 => "adventure",
        3 => "spectator",
        _ => "unknown",
    };

    private static string Difficulty(int? difficulty) => difficulty switch
    {
        0 => "peaceful",
        1 => "easy",
        2 => "normal",
        3 => "hard",
        _ => "unknown",
    };

    private static string Human(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}

/// <summary>One world in the typed list payload.</summary>
public sealed record MinecraftWorldView(
    string Directory,
    string Name,
    string? Version,
    long? Seed,
    int? GameType,
    int? Difficulty,
    bool Hardcore,
    long? LastPlayedMillis,
    long SizeBytes,
    string? ReadError);

/// <summary>The worlds of one instance.</summary>
public sealed record MinecraftWorldList(string Instance, IReadOnlyList<MinecraftWorldView> Worlds);

/// <summary>An export or backup outcome.</summary>
public sealed record MinecraftWorldArchiveView(
    string Instance,
    string World,
    string File,
    int Files,
    long Bytes,
    int SkippedLinks);

/// <summary>An import outcome.</summary>
public sealed record MinecraftWorldImportView(
    string Instance,
    string World,
    string Source,
    string Path);

/// <summary>One launcher-managed world backup.</summary>
public sealed record MinecraftWorldBackupView(string Name, long Bytes, DateTimeOffset WrittenUtc);

/// <summary>The launcher-managed backups of one instance.</summary>
public sealed record MinecraftWorldBackupList(
    string Instance,
    IReadOnlyList<MinecraftWorldBackupView> Backups);

/// <summary>The typed outcome of deleting one world directory.</summary>
public sealed record MinecraftWorldDeleteView(string Instance, string World, bool Deleted);
