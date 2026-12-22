using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>What an exported instance package contains.</summary>
public enum HytalePackageKind
{
    /// <summary>The game tree, saves, mods and a mod list.</summary>
    Build,

    /// <summary>The game tree only.</summary>
    Game,

    /// <summary>The instance's mods only, for import into another instance.</summary>
    Modpack,
}

/// <summary>How an instance package is written.</summary>
public enum HytalePackageFormat
{
    /// <summary>A template manifest with no file bytes; valid for <see cref="HytalePackageKind.Build"/>
    /// and <see cref="HytalePackageKind.Game"/>.</summary>
    Json,

    /// <summary>A ZIP holding the manifest and the packaged files.</summary>
    Zip,
}

/// <summary>What one export wrote: its kind, format, destination and the bytes behind them.</summary>
public sealed record HytalePackageResult(
    string Kind,
    string Format,
    string Destination,
    int Files,
    long Bytes);

/// <summary>What one package import produced. The shape is intentionally distinct from
/// <see cref="HytaleImportResult"/>, which is the older HyPrism profile/instance import.</summary>
public sealed record HytaleInstanceImportResult(
    string Format,
    string Kind,
    bool Registered,
    string? InstanceId,
    string? InstanceName,
    string GameDirectory,
    string? UserDataDirectory,
    string? Branch,
    string? Build,
    string? VersionName,
    bool ClientInstalled,
    int Files,
    string Next);

/// <summary>Exports and imports the portable instance package: a manifest plus game files,
/// launcher-owned saves, mods, or a modpack. Every export needs <c>--allow-write</c> and refuses a
/// destination inside the tree it is reading. Every import extracts into a launcher-owned staging
/// directory first, rejects traversal and links through <see cref="Archives"/>, and never
/// overwrites an existing instance.</summary>
public sealed class HytaleInstancePackage
{
    private const string ManifestName = "hytale-package.json";
    private const string ContentLockName = "hytale/content.json";
    private const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly ArchiveLimits ImportLimits = new()
    {
        MaxEntries = 300_000,
        MaxEntryBytes = 2L * 1024 * 1024 * 1024,
        MaxTotalBytes = 64L * 1024 * 1024 * 1024,
    };

    private static readonly EnumerationOptions Entries = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
    };

    private readonly HytaleGame _game;
    private readonly HytaleInstaller _installer;
    private readonly HytaleContentState _content;
    private readonly ISelectedFileAccess? _selectedFiles;
    private readonly string? _stagingRoot;

    /// <summary>Creates the package surface over local instance state and the official installer
    /// used for a <c>.pwr</c> import. A host-selected-file seam routes imports and exports through
    /// bounded host copies; null keeps the direct in-process path.</summary>
    public HytaleInstancePackage(
        HytaleGame game,
        HytaleInstaller installer,
        ISelectedFileAccess? selectedFiles = null,
        string? stagingRoot = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _installer = installer ?? throw new ArgumentNullException(nameof(installer));
        _content = new HytaleContentState(game.State);
        _selectedFiles = selectedFiles;
        _stagingRoot = string.IsNullOrWhiteSpace(stagingRoot)
            ? null
            : Path.GetFullPath(stagingRoot);
    }

    /// <summary>Writes one package. A JSON export writes only the manifest template; a ZIP export
    /// streams the manifest and files through a temporary sibling and moves it into place.</summary>
    public async Task<HytalePackageResult> ExportAsync(
        string instanceReference,
        string destinationPath,
        HytalePackageKind kind,
        HytalePackageFormat format,
        bool allowWrite,
        CancellationToken ct = default)
    {
        if (!allowWrite)
        {
            throw new HytaleException(
                "Exporting a Hytale package writes a file; re-run with --allow-write.");
        }

        if (format == HytalePackageFormat.Json && kind == HytalePackageKind.Modpack)
        {
            throw new HytaleException(
                "A JSON package template carries no mod bytes; export a modpack as a ZIP.");
        }

        var instance = await _game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        if (kind != HytalePackageKind.Modpack && !Directory.Exists(instance.GameDirectory))
        {
            throw new HytaleException(
                $"The Hytale instance '{instance.Name}' has no game directory at "
                + $"'{instance.GameDirectory}'.");
        }

        if (kind == HytalePackageKind.Modpack
            && !Directory.Exists(HytaleLayout.Mods(instance.UserDataDirectory)))
        {
            throw new HytaleException(
                $"The Hytale instance '{instance.Name}' has no UserData/Mods directory.");
        }

        var finalDestination = DestinationFile(destinationPath, instance.Name, kind, format);
        RefuseInsideSource(finalDestination, SourceRoots(instance, kind));
        var mods = kind == HytalePackageKind.Game
            ? []
            : new HytaleMods(_game).List(instance);
        var manifest = ManifestFor(instance, kind, mods);
        string? stagingDirectory = null;
        var destination = finalDestination;
        if (_selectedFiles is not null)
        {
            if (string.IsNullOrWhiteSpace(_stagingRoot))
            {
                throw new HytaleException(
                    "Exporting to a host-selected file needs a module staging directory.");
            }

            stagingDirectory = Directory.CreateDirectory(Path.Combine(
                _stagingRoot, "export-" + Guid.NewGuid().ToString("N"))).FullName;
            destination = Path.Combine(stagingDirectory, Path.GetFileName(finalDestination));
        }

        try
        {
            HytalePackageResult result;
            if (format == HytalePackageFormat.Json)
            {
                await AtomicFile.WriteJsonAsync(destination, manifest, ManifestJson, ct: ct)
                    .ConfigureAwait(false);
                result = new HytalePackageResult(
                    KindName(kind),
                    "json",
                    destination,
                    0,
                    new FileInfo(destination).Length);
            }
            else
            {
                var (files, bytes) = await WriteZipAsync(
                    instance, kind, manifest, destination, ct).ConfigureAwait(false);
                result = new HytalePackageResult(KindName(kind), "zip", destination, files, bytes);
            }

            if (_selectedFiles is null)
                return result;
            var exported = await _selectedFiles.ExportOutputAsync(
                new SelectedFileExportRequest(destination, finalDestination, Replace: true),
                ct).ConfigureAwait(false);
            return result with { Destination = exported.Path };
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
        }
    }

    /// <summary>Imports a ZIP, JSON template or <c>.pwr</c> package. ZIP and JSON imports write a
    /// launcher-owned instance record; a <c>.pwr</c> package installs the official client layout
    /// and returns the facts the caller registers from.</summary>
    public async Task<HytaleInstanceImportResult> ImportAsync(
        string path,
        string? name,
        string? instanceReference,
        bool allowWrite,
        bool allowDownload,
        CancellationToken ct = default)
    {
        if (!allowWrite)
        {
            throw new HytaleException(
                "Importing a Hytale package writes instances; re-run with --allow-write.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var original = Path.GetFullPath(path.Trim());
        using var staged = _selectedFiles is null
            ? null
            : await HytaleSelectedFiles
                .StageAsync(_selectedFiles, original, _stagingRoot, ct)
                .ConfigureAwait(false);
        var source = _selectedFiles is null ? original : staged!.Path;
        if (!File.Exists(source))
            throw new HytaleException($"Hytale package '{original}' does not exist.");

        var format = DetectFormat(source);
        if (string.Equals(format, "pwr", StringComparison.Ordinal) && !allowDownload)
        {
            throw new HytaleException(
                "A .pwr import may fetch the Butler extraction tool; re-run with "
                + "--allow-download.");
        }

        return format switch
        {
            "pwr" => await ImportPwrAsync(source, ct).ConfigureAwait(false),
            "json" => await ImportTemplateAsync(
                ReadManifest(source), name, ct).ConfigureAwait(false),
            _ => await ImportZipAsync(source, name, instanceReference, ct).ConfigureAwait(false),
        };
    }

    private async Task<HytaleInstanceImportResult> ImportZipAsync(
        string source,
        string? name,
        string? instanceReference,
        CancellationToken ct)
    {
        var incoming = Path.Combine(
            _game.State.Root,
            "incoming",
            Guid.NewGuid().ToString("n", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(incoming);
        try
        {
            try
            {
                await Archives.ExtractAsync(source, incoming, ImportLimits, ct: ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is PathSafetyException or ArchiveLimitException or InvalidDataException)
            {
                throw new HytaleException(
                    $"The Hytale package is invalid: {exception.Message}", exception);
            }

            var manifestPath = Path.Combine(incoming, ManifestName);
            if (!File.Exists(manifestPath))
            {
                throw new HytaleException(
                    $"The Hytale package has no '{ManifestName}' manifest.");
            }

            var manifest = ReadManifest(manifestPath);
            var contentLock = ReadContentLock(incoming);
            var game = Path.Combine(incoming, "game");
            var mods = Path.Combine(incoming, "mods");
            var userMods = Path.Combine(incoming, "userdata", "Mods");
            if (Directory.Exists(game))
            {
                if (!string.IsNullOrWhiteSpace(instanceReference))
                {
                    throw new HytaleException(
                        "A build package creates its own launcher-owned instance; --instance is "
                        + "only for a modpack.");
                }

                return await ImportBuildAsync(manifest, name, incoming, contentLock, ct)
                    .ConfigureAwait(false);
            }

            if (Directory.Exists(mods))
                return await ImportModsAsync(manifest, mods, contentLock, instanceReference, ct)
                    .ConfigureAwait(false);
            if (Directory.Exists(userMods))
                return await ImportModsAsync(
                    manifest, userMods, contentLock, instanceReference, ct)
                    .ConfigureAwait(false);
            throw new HytaleException(
                "The Hytale package contains neither a 'game/' tree nor a 'mods/' tree.");
        }
        finally
        {
            TryDeleteDirectory(incoming);
        }
    }

    private async Task<HytaleInstanceImportResult> ImportBuildAsync(
        HytalePackageManifest manifest,
        string? name,
        string incoming,
        HytaleContentLock? contentLock,
        CancellationToken ct)
    {
        var document = await _game.State.ReadAsync(ct).ConfigureAwait(false);
        var displayName = UniqueName(DisplayName(name ?? manifest.Name), document);
        var id = UniqueId(HytaleIds.Slug(displayName), document);
        var instanceRoot = Path.Combine(_game.State.InstancesRoot, id);
        Directory.CreateDirectory(instanceRoot);
        var game = Path.Combine(instanceRoot, "game");
        var userData = Path.Combine(instanceRoot, "UserData");
        Directory.Move(Path.Combine(incoming, "game"), game);
        var packagedUserData = Path.Combine(incoming, "userdata");
        var hasUserData = Directory.Exists(packagedUserData);
        if (hasUserData)
            Directory.Move(packagedUserData, userData);
        else
            Directory.CreateDirectory(userData);

        var files = CountFiles(game) + CountFiles(userData);
        var instance = new HytaleInstance(
            id,
            displayName,
            "imported",
            game,
            userData,
            OwnsUserData: true,
            JavaExecutable: null,
            Branch(manifest.Branch),
            manifest.Build,
            manifest.VersionName,
            "package",
            Notes: manifest.Notes,
            Description: manifest.Description,
            Environment: manifest.Environment);
        await _game.State
            .AddInstanceAsync(instance, document.Instances.Count == 0, ct)
            .ConfigureAwait(false);
        MergeContentLock(instance, contentLock);
        await _game.Deployment.AdoptAsync(instance, _content.Read(instance.Id), ct)
            .ConfigureAwait(false);
        var installed = File.Exists(HytaleLayout.ClientExecutable(game));
        return new HytaleInstanceImportResult(
            "zip",
            hasUserData ? "build" : "game",
            Registered: true,
            instance.Id,
            instance.Name,
            game,
            userData,
            instance.Branch,
            instance.Build,
            instance.VersionName,
            installed,
            files,
            installed ? "rl hytale play --allow-launch" : NextInstall(instance.Branch));
    }

    private async Task<HytaleInstanceImportResult> ImportModsAsync(
        HytalePackageManifest manifest,
        string sourceMods,
        HytaleContentLock? contentLock,
        string? instanceReference,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceReference))
        {
            throw new HytaleException(
                "A modpack package installs into an existing instance; pass --instance NAME.");
        }

        var instance = await _game
            .ResolveInstanceAsync(instanceReference, ct)
            .ConfigureAwait(false);
        var destination = HytaleLayout.Mods(instance.UserDataDirectory);
        var entries = Directory.EnumerateFileSystemEntries(sourceMods, "*", Entries).ToArray();
        foreach (var entry in entries)
        {
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if (File.Exists(target) || Directory.Exists(target))
            {
                throw new HytaleException(
                    $"The modpack package would overwrite '{target}'; remove it and retry.");
            }
        }

        Directory.CreateDirectory(destination);
        var files = 0;
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                var target = Path.Combine(destination, Path.GetFileName(entry));
                Directory.Move(entry, target);
                files += CountFiles(target);
            }
            else
            {
                File.Move(entry, Path.Combine(destination, Path.GetFileName(entry)));
                files++;
            }
        }

        MergeContentLock(instance, contentLock);
        await _game.Deployment.AdoptAsync(instance, _content.Read(instance.Id), ct)
            .ConfigureAwait(false);
        return new HytaleInstanceImportResult(
            "zip",
            "modpack",
            Registered: false,
            instance.Id,
            instance.Name,
            instance.GameDirectory,
            instance.UserDataDirectory,
            instance.Branch,
            instance.Build,
            instance.VersionName,
            File.Exists(HytaleLayout.ClientExecutable(instance.GameDirectory)),
            files,
            "rl hytale mods list");
    }

    private async Task<HytaleInstanceImportResult> ImportTemplateAsync(
        HytalePackageManifest manifest,
        string? name,
        CancellationToken ct)
    {
        var document = await _game.State.ReadAsync(ct).ConfigureAwait(false);
        var displayName = UniqueName(DisplayName(name ?? manifest.Name), document);
        var id = UniqueId(HytaleIds.Slug(displayName), document);
        var instanceRoot = Path.Combine(_game.State.InstancesRoot, id);
        var game = Path.Combine(instanceRoot, "game");
        var userData = Path.Combine(instanceRoot, "UserData");
        Directory.CreateDirectory(game);
        Directory.CreateDirectory(userData);
        var instance = new HytaleInstance(
            id,
            displayName,
            "imported",
            game,
            userData,
            OwnsUserData: true,
            JavaExecutable: null,
            Branch(manifest.Branch),
            manifest.Build,
            manifest.VersionName,
            "package",
            Notes: manifest.Notes,
            Description: manifest.Description,
            Environment: manifest.Environment);
        await _game.State
            .AddInstanceAsync(instance, document.Instances.Count == 0, ct)
            .ConfigureAwait(false);
        return new HytaleInstanceImportResult(
            "json",
            "template",
            Registered: true,
            instance.Id,
            instance.Name,
            game,
            userData,
            instance.Branch,
            instance.Build,
            instance.VersionName,
            ClientInstalled: false,
            Files: 0,
            NextInstall(instance.Branch));
    }

    private async Task<HytaleInstanceImportResult> ImportPwrAsync(
        string source,
        CancellationToken ct)
    {
        var install = await _installer.InstallAsync(
            new HytaleInstallRequest(ArchivePath: source, Force: true),
            ct: ct).ConfigureAwait(false);
        var installed = File.Exists(install.ClientExecutable);
        return new HytaleInstanceImportResult(
            "pwr",
            "client",
            Registered: false,
            InstanceId: null,
            InstanceName: null,
            install.GameDirectory,
            UserDataDirectory: null,
            install.Patchline,
            Build: install.Build?.ToString(CultureInfo.InvariantCulture),
            install.Version,
            installed,
            Files: 0,
            "rl hytale instance add NAME --game-dir " + install.GameDirectory);
    }

    private async Task<(int Files, long Bytes)> WriteZipAsync(
        HytaleInstance instance,
        HytalePackageKind kind,
        HytalePackageManifest manifest,
        string destination,
        CancellationToken ct)
    {
        var entries = PackageEntries(instance, kind);
        var result = await GamePackageArchive.CreateAsync(
            new GamePackageCreateRequest(destination, entries, SourceRoots(instance, kind)),
            async (zip, token) =>
            {
                await WriteManifestAsync(zip, manifest, token).ConfigureAwait(false);
                if (kind is HytalePackageKind.Build or HytalePackageKind.Modpack)
                    await WriteContentLockAsync(zip, instance, token).ConfigureAwait(false);
            },
            ct: ct).ConfigureAwait(false);
        return (result.Files, result.Bytes);
    }

    private async Task WriteContentLockAsync(
        ZipArchive zip,
        HytaleInstance instance,
        CancellationToken ct)
    {
        var lockDocument = _content.Read(instance.Id);
        var entry = zip.CreateEntry(ContentLockName, CompressionLevel.Optimal);
        await using var output = entry.Open();
        await JsonSerializer.SerializeAsync(output, lockDocument, ManifestJson, ct)
            .ConfigureAwait(false);
    }

    private static List<GamePackageEntry> PackageEntries(
        HytaleInstance instance,
        HytalePackageKind kind)
    {
        var entries = new List<GamePackageEntry>();
        if (kind != HytalePackageKind.Modpack)
        {
            AddTree(entries, instance.GameDirectory, "game", skipUserData: true);
        }

        if (kind == HytalePackageKind.Build)
        {
            AddTree(entries, HytaleLayout.Saves(instance.UserDataDirectory),
                "userdata/Saves", skipUserData: false);
            AddTree(entries, HytaleLayout.Mods(instance.UserDataDirectory),
                "userdata/Mods", skipUserData: false);
        }
        else if (kind == HytalePackageKind.Modpack)
        {
            AddTree(entries, HytaleLayout.Mods(instance.UserDataDirectory),
                "mods", skipUserData: false);
        }

        return entries;
    }

    private static void AddTree(
        List<GamePackageEntry> entries,
        string root,
        string prefix,
        bool skipUserData)
    {
        foreach (var (path, relative) in EnumerateFiles(root, skipUserData))
            entries.Add(new GamePackageEntry(path, prefix + "/" + relative));
    }

    private static async Task WriteManifestAsync(
        ZipArchive zip,
        HytalePackageManifest manifest,
        CancellationToken ct)
    {
        var entry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
        await using var output = entry.Open();
        await JsonSerializer.SerializeAsync(output, manifest, ManifestJson, ct).ConfigureAwait(false);
    }

    private static IEnumerable<(string Path, string Relative)> EnumerateFiles(
        string root,
        bool skipUserData)
    {
        if (!Directory.Exists(root))
            yield break;
        var pending = new Stack<(string Directory, string Relative)>();
        pending.Push((root, string.Empty));
        while (pending.Count > 0)
        {
            var (directory, relative) = pending.Pop();
            string[] children;
            try
            {
                children = Directory
                    .EnumerateFileSystemEntries(directory, "*", Entries)
                    .Order(StringComparer.Ordinal)
                    .ToArray();
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (relative.Length == 0
                    && skipUserData
                    && string.Equals(name, "UserData", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var childRelative = relative.Length == 0 ? name : relative + "/" + name;
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(child);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                if (IsLink(child, attributes))
                    continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push((child, childRelative));
                    continue;
                }

                yield return (child, childRelative);
            }
        }
    }

    private static bool IsLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return true;
        try
        {
            var info = (FileSystemInfo)((attributes & FileAttributes.Directory) != 0
                ? new DirectoryInfo(path)
                : new FileInfo(path));
            return info.LinkTarget is not null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static HytaleContentLock? ReadContentLock(string incoming)
    {
        var path = Path.Combine(incoming, ContentLockName);
        if (!File.Exists(path))
            return null;
        try
        {
            var document = AtomicFile.ReadJson<HytaleContentLock>(path, AtomicFile.JsonOptions);
            return document is null || document.SchemaVersion != HytaleContentState.SchemaVersion
                ? null
                : document with { Entries = document.Entries ?? [] };
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return null;
        }
    }

    private void MergeContentLock(
        HytaleInstance instance,
        HytaleContentLock? imported)
    {
        if (imported is null || imported.Entries.Count == 0)
            return;
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        var existing = _content.Read(instance.Id);
        var entries = existing.Entries
            .ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        foreach (var entry in imported.Entries)
        {
            if (!PathSafety.TryFileStem(entry.FileName, 255, out _))
                continue;
            var managed = !string.IsNullOrWhiteSpace(entry.Source)
                || !string.IsNullOrWhiteSpace(entry.ProjectId);
            if (managed && !HytaleContentDeployment.IsManagedEntryValid(entry))
                continue;
            if (!File.Exists(Path.Combine(mods, entry.FileName))
                && !File.Exists(Path.Combine(mods, entry.FileName + ".disabled")))
            {
                continue;
            }

            entries[entry.Key] = entry;
        }

        _content.Write(instance.Id, existing with { Entries = entries.Values.ToArray() });
    }

    private static HytalePackageManifest ManifestFor(
        HytaleInstance instance,
        HytalePackageKind kind,
        IReadOnlyList<HytaleModInfo> mods) => new()
    {
        SchemaVersion = CurrentSchema,
        Name = instance.Name,
        Branch = instance.Branch,
        Build = instance.Build,
        VersionName = instance.VersionName,
        Source = instance.Source,
        Notes = instance.Notes,
        Description = instance.Description,
        Environment = instance.Environment,
        Mods = kind == HytalePackageKind.Game
            ? []
            :
            [
                .. mods.Select(mod => new HytalePackageMod(
                    mod.File,
                    mod.Kind,
                    string.IsNullOrWhiteSpace(mod.Id) ? null : mod.Id,
                    string.IsNullOrWhiteSpace(mod.Version) ? null : mod.Version)),
            ],
    };

    private static HytalePackageManifest ReadManifest(string path)
    {
        HytalePackageManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<HytalePackageManifest>(
                File.ReadAllText(path), ManifestJson);
        }
        catch (JsonException exception)
        {
            throw new HytaleException(
                $"The Hytale package manifest is not valid JSON: {exception.Message}", exception);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new HytaleException(
                $"The Hytale package manifest could not be read: {exception.Message}", exception);
        }

        if (manifest is null)
            throw new HytaleException("The Hytale package manifest is empty.");
        if (manifest.SchemaVersion is not int schema || schema != CurrentSchema)
        {
            throw new HytaleException(
                "The Hytale package manifest has no supported schema version; this launcher "
                + $"understands schema {CurrentSchema}.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name))
            throw new HytaleException("The Hytale package manifest has no instance name.");

        return manifest with { Mods = manifest.Mods ?? [] };
    }

    private static IReadOnlyList<string> SourceRoots(
        HytaleInstance instance,
        HytalePackageKind kind) => kind switch
        {
            HytalePackageKind.Game => [instance.GameDirectory],
            HytalePackageKind.Modpack => [HytaleLayout.Mods(instance.UserDataDirectory)],
            _ =>
            [
                instance.GameDirectory,
                instance.UserDataDirectory,
                HytaleLayout.Saves(instance.UserDataDirectory),
                HytaleLayout.Mods(instance.UserDataDirectory),
            ],
        };

    private static void RefuseInsideSource(string destination, IReadOnlyList<string> roots)
    {
        var full = Path.GetFullPath(destination);
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
                continue;
            if (PathSafety.IsWithin(root, full))
            {
                throw new HytaleException(
                    $"Refusing to export into '{full}', inside the source tree '{root}'. Choose a "
                    + "destination outside the instance's game and user-data folders.");
            }
        }
    }

    private static string DestinationFile(
        string path,
        string instanceName,
        HytalePackageKind kind,
        HytalePackageFormat format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var trimmed = path.Trim();
        var full = Path.GetFullPath(trimmed);
        if (Directory.Exists(full)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar))
        {
            var suffix = kind.ToString().ToLowerInvariant()
                + (format == HytalePackageFormat.Json ? ".json" : ".zip");
            return Path.Combine(full, HytaleIds.Slug(instanceName) + "-" + suffix);
        }

        return full;
    }

    private static string DetectFormat(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ".pwr", StringComparison.OrdinalIgnoreCase))
            return "pwr";
        if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase))
            return "json";
        if (string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase))
            return "zip";

        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[4];
        var read = stream.Read(header);
        if (read >= 2 && header[0] == 'P' && header[1] == 'K')
            return "zip";
        if (read > 0 && header[0] == '{')
            return "json";
        throw new HytaleException(
            $"'{path}' is not a Hytale package: expected a .zip, .pwr or .json file.");
    }

    private static string DisplayName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new HytaleException("A Hytale package needs an instance name.");
        var name = value.Trim();
        if (name.Length > 64 || name.Any(char.IsControl))
        {
            throw new HytaleException(
                "A Hytale instance name must be 1-64 printable characters.");
        }

        return name;
    }

    private static string UniqueName(string name, HytaleStateDocument document)
    {
        if (!document.Instances.Any(item => string.Equals(
            item.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return name;
        }

        for (var suffix = 2; ; suffix++)
        {
            var candidate = name + " (" + suffix.ToString(CultureInfo.InvariantCulture) + ")";
            if (!document.Instances.Any(item => string.Equals(
                item.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
    }

    private string UniqueId(string slug, HytaleStateDocument document) => HytaleIds.Unique(
        slug,
        candidate => document.Instances.Any(item => string.Equals(
            item.Id, candidate, StringComparison.Ordinal))
            || Directory.Exists(Path.Combine(_game.State.InstancesRoot, candidate)));

    private static string Branch(string? branch) =>
        string.IsNullOrWhiteSpace(branch) ? "release" : branch.Trim();

    private static string NextInstall(string branch) =>
        "rl hytale install --patchline " + branch;

    private static string KindName(HytalePackageKind kind) => kind switch
    {
        HytalePackageKind.Game => "game",
        HytalePackageKind.Modpack => "modpack",
        _ => "build",
    };

    private static int CountFiles(string root)
    {
        var count = 0;
        foreach (var _ in EnumerateFiles(root, skipUserData: false))
            count++;
        return count;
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
            // A leftover temporary file never replaces the destination.
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Staging under the launcher's state root is reclaimable on the next import.
        }
    }

    private sealed record HytalePackageManifest
    {
        public int? SchemaVersion { get; init; }

        public string? Name { get; init; }

        public string? Branch { get; init; }

        public string? Build { get; init; }

        public string? VersionName { get; init; }

        public string? Source { get; init; }

        public string? Notes { get; init; }

        public string? Description { get; init; }

        public Dictionary<string, string>? Environment { get; init; }

        public IReadOnlyList<HytalePackageMod>? Mods { get; init; }
    }

    private sealed record HytalePackageMod(
        string File,
        string Kind,
        string? Id,
        string? Version);
}
