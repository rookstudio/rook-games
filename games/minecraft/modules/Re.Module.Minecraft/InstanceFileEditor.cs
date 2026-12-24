using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Worlds;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>The file side of the inspected-instance editor: a bounded snapshot of important
/// existing folders and local worlds, plus copying and importing one world into the exact
/// instance the caller named. Every path is derived from the instance's durable storage root;
/// no method resolves the selected instance, and any refusal is a bounded
/// <see cref="SurfaceEditException"/> carrying no physical path.</summary>
internal sealed class InstanceFileEditor(KernelWorkspace workspace)
{
    private const int MaxNameLength = 255;
    private const int MaxArchivePathLength = 4096;

    private static readonly (string Folder, string Label)[] KnownFolders =
    [
        ("saves", "Saves"),
        ("config", "Config"),
        ("mods", "Mods"),
        ("resourcepacks", "Resource packs"),
        ("shaderpacks", "Shader packs"),
        ("screenshots", "Screenshots"),
        ("logs", "Logs"),
        ("crash-reports", "Crash reports"),
        ("datapacks", "Data packs"),
    ];

    private readonly KernelWorkspace _workspace =
        workspace ?? throw new ArgumentNullException(nameof(workspace));

    /// <summary>Reads the instance's safe root, its important existing local folders and its
    /// worlds without computing recursive sizes. Worlds are ordered newest first by the existing
    /// safe world listing; a symbolic link is never exposed as a trusted folder or world. A
    /// missing instance directory is the empty state: an empty root and empty lists.</summary>
    public EditorFiles Read(MinecraftInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var root = ResolveInstanceRoot(instance);
        if (TraversesLink(Path.GetFullPath(_workspace.World), root))
            throw Refusal("The instance folder contains a symbolic link and cannot be shown.");
        if (!Directory.Exists(root))
            return new EditorFiles(string.Empty, [], []);

        var folders = new List<EditorFolder>(KnownFolders.Length);
        foreach (var (folder, label) in KnownFolders)
        {
            var path = Path.Combine(root, folder);
            if (Directory.Exists(path) && !IsLinkOrUnsafe(path))
                folders.Add(new EditorFolder(label, path));
        }

        var worlds = ReadWorlds(root);
        return new EditorFiles(root, folders.ToArray(), worlds);
    }

    /// <summary>Copies one local world under another folder name. The copy is built in a hidden
    /// sibling staging directory and moved into place only after it completed, so a failure never
    /// publishes a partial world or leaves a staging directory behind. The destination is never
    /// overwritten, traversal names are refused, and an existing directory, file or symbolic link
    /// at the destination is a collision.</summary>
    public async Task CopyAsync(
        MinecraftInstance instance,
        string world,
        string name,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ct.ThrowIfCancellationRequested();

        var sourceName = ValidateExistingWorldName(world);
        var targetName = ValidateNewWorldName(name, "Enter a folder name for the world copy.");
        if (string.Equals(sourceName, targetName, PathComparison))
            throw Refusal("Choose a different folder name for the copy.");

        var root = ResolveInstanceRoot(instance);
        var workspaceWorld = Path.GetFullPath(_workspace.World);
        var saves = Path.Combine(root, "saves");
        if (TraversesLink(workspaceWorld, saves))
            throw Refusal("The worlds folder contains a symbolic link and cannot be used.");
        if (!Directory.Exists(saves))
            throw Refusal("The selected world no longer exists. Refresh the list and try again.");

        string source;
        string target;
        try
        {
            source = MinecraftWorlds.WorldPath(saves, sourceName);
            target = MinecraftWorlds.WorldPath(saves, targetName);
        }
        catch (Exception exception) when (
            exception is PathSafetyException or ArgumentException or NotSupportedException)
        {
            throw Refusal("The world folder name is not valid.");
        }

        if (IsLinkOrUnsafe(source) || !Directory.Exists(source))
            throw Refusal("The selected world no longer exists or is not a regular folder.");
        if (EntryExists(target))
            throw Refusal("A world with that folder name already exists. Choose another name.");

        var staging = Path.Combine(saves, ".copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            await MinecraftWorlds.CopyAsync(source, staging, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (EntryExists(target))
                throw Refusal("A world with that folder name already exists. Choose another name.");
            Directory.Move(staging, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or NotSupportedException or PathSafetyException)
        {
            if (EntryExists(target))
                throw Refusal("A world with that folder name already exists. Choose another name.");
            throw Refusal(
                "The world could not be copied. Check that the game is closed and try again.");
        }
        finally
        {
            CleanupStaging(staging);
        }
    }

    /// <summary>Imports one explicitly selected local world zip through the existing confined
    /// world import. An empty or whitespace name lets the archive's level name or file name
    /// choose the folder; a non-empty name is a single validated folder name. An existing world
    /// or symbolic link at the destination is refused, and a failed import leaves no partial
    /// world or newly created empty instance folders behind.</summary>
    public async Task ImportAsync(
        MinecraftInstance instance,
        string archive,
        string name,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ct.ThrowIfCancellationRequested();

        var sourceArchive = ValidateArchivePath(archive);
        var requestedName = string.IsNullOrWhiteSpace(name) ? null :
            ValidateNewWorldName(name.Trim(), "Enter a folder name.");
        var root = ResolveInstanceRoot(instance);
        var workspaceWorld = Path.GetFullPath(_workspace.World);
        var saves = Path.Combine(root, "saves");
        if (TraversesLink(workspaceWorld, saves))
            throw Refusal("The worlds folder contains a symbolic link and cannot be used.");

        var rootExisted = Directory.Exists(root);
        var savesExisted = Directory.Exists(saves);
        if (Directory.Exists(saves) && !IsLinkOrUnsafe(saves))
        {
            if (ContainsLinkEntry(saves))
            {
                throw Refusal(
                    "The worlds folder contains a symbolic link. Remove it before importing a world.");
            }

            if (requestedName is not null)
            {
                string target;
                try
                {
                    var folder = MinecraftWorlds.DirectoryName(
                        requestedName, Path.GetFileNameWithoutExtension(sourceArchive));
                    target = MinecraftWorlds.WorldPath(saves, folder);
                }
                catch (Exception exception) when (
                    exception is PathSafetyException or ArgumentException or NotSupportedException)
                {
                    throw Refusal("The world folder name is not valid. Choose a different name.");
                }

                if (EntryExists(target))
                {
                    throw Refusal(
                        "A world with that folder name already exists. Choose another name.");
                }
            }
        }

        var imported = false;
        try
        {
            await MinecraftWorlds.ImportAsync(
                    sourceArchive,
                    saves,
                    requestedName,
                    ct,
                    Path.GetFileName(sourceArchive))
                .ConfigureAwait(false);
            imported = true;
        }
        catch (Exception exception) when (
            exception is PathSafetyException or ArgumentException or NotSupportedException)
        {
            throw Refusal("The world folder name or archive location is not valid.");
        }
        catch (InvalidDataException)
        {
            throw Refusal("That archive does not contain a valid Minecraft world.");
        }
        catch (Exception exception) when (
            exception is ArchiveLimitException or ArchiveUnsupportedException)
        {
            throw Refusal(
                "That archive is not a safe world zip or contains entries this import cannot unpack.");
        }
        catch (IOException exception) when (
            exception.Message.Contains("already exists", StringComparison.Ordinal))
        {
            throw Refusal("A world with that folder name already exists. Choose another name.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw Refusal("The world could not be imported. Check the archive and try again.");
        }
        finally
        {
            if (!imported)
                CleanupFailedImport(root, saves, rootExisted, savesExisted);
        }
    }

    private static EditorWorld[] ReadWorlds(string root)
    {
        var saves = Path.Combine(root, "saves");
        if (!Directory.Exists(saves) || IsLinkOrUnsafe(saves))
            return [];

        IReadOnlyList<MinecraftWorld> listed;
        try
        {
            listed = MinecraftWorlds.List(saves, includeSize: false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return [];
        }

        var worlds = new List<EditorWorld>(listed.Count);
        foreach (var world in listed)
        {
            var path = Path.GetFullPath(world.Path);
            if (!StrictlyWithin(root, path)
                || !StrictlyWithin(saves, path)
                || IsLinkOrUnsafe(path)
                || !Directory.Exists(path))
            {
                continue;
            }

            var versionName = world.Level?.VersionName;
            worlds.Add(new EditorWorld(
                world.Name,
                world.DisplayName,
                string.IsNullOrWhiteSpace(versionName) ? "unknown" : versionName,
                LastPlayed(world),
                world.ReadError is not null,
                path));
        }

        return worlds.ToArray();
    }

    private static DateTimeOffset? LastPlayed(MinecraftWorld world)
    {
        if (world.Level?.LastPlayedMillis is not { } millis)
            return null;
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(millis);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private string ResolveInstanceRoot(MinecraftInstance instance)
    {
        string world;
        try
        {
            world = Path.GetFullPath(_workspace.World);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Refusal("The instance folder cannot be resolved.");
        }

        string root;
        try
        {
            root = PathSafety.CombineWithin(world, instance.StorageRoot);
        }
        catch (Exception exception) when (
            exception is PathSafetyException
                or ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            throw Refusal("The instance folder is not in a safe location.");
        }

        if (!StrictlyWithin(world, root))
            throw Refusal("The instance folder is not in a safe location.");
        return root;
    }

    private static string ValidateExistingWorldName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !PathSafety.TryFileStem(value, MaxNameLength, out _))
        {
            throw Refusal("The selected world is not valid. Refresh the list and try again.");
        }

        return value;
    }

    private static string ValidateNewWorldName(string? value, string requiredMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw Refusal(requiredMessage);
        if (!PathSafety.TryFileStem(value, MaxNameLength, out _) || value[0] == '.')
        {
            throw Refusal("The world folder name is not valid. Choose a different name.");
        }

        return value;
    }

    private static string ValidateArchivePath(string? archive)
    {
        if (string.IsNullOrWhiteSpace(archive)
            || archive.Length > MaxArchivePathLength
            || archive.Any(char.IsControl)
            || !Path.IsPathFullyQualified(archive)
            || (OperatingSystem.IsWindows() && Path.GetPathRoot(archive)?.Length != 3))
        {
            throw Refusal("Choose an exact local .zip world archive to import.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(archive);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw Refusal("The selected archive location is not valid.");
        }

        if (!string.Equals(Path.GetExtension(full), ".zip", StringComparison.OrdinalIgnoreCase))
            throw Refusal("Choose a .zip world archive to import.");
        if (IsLinkEntry(full))
            throw Refusal("Choose a regular local .zip world archive to import.");

        try
        {
            var attributes = File.GetAttributes(full);
            if ((attributes
                    & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device))
                != 0)
            {
                throw Refusal("Choose a regular local .zip world archive to import.");
            }
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException)
        {
            throw Refusal("Choose an existing local .zip world archive to import.");
        }

        return full;
    }

    private static void CleanupFailedImport(
        string root,
        string saves,
        bool rootExisted,
        bool savesExisted)
    {
        if (!savesExisted)
            DeleteIfEmpty(saves);
        if (!rootExisted)
            DeleteIfEmpty(root);
    }

    private static void DeleteIfEmpty(string path)
    {
        try
        {
            if (IsLinkOrUnsafe(path) || !Directory.Exists(path))
                return;
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            if (entries.MoveNext())
                return;
            Directory.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static void CleanupStaging(string path)
    {
        try
        {
            if (IsLinkEntry(path))
            {
                File.Delete(path);
                return;
            }

            if (!Directory.Exists(path))
                return;
            MinecraftWorlds.DeleteTree(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static bool ContainsLinkEntry(string directory)
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                if (IsLinkOrUnsafe(entry))
                    return true;
            }

            return false;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return true;
        }
    }

    /// <summary>True when any component below <paramref name="root"/> down to
    /// <paramref name="target"/> is a symbolic link, reparse point or otherwise unsafe entry.
    /// A missing component is not a link; the instance root is created lazily by import.</summary>
    internal static bool TraversesLink(string root, string target)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var targetFull = Path.GetFullPath(target);
        if (!StrictlyWithin(rootFull, targetFull))
            return true;

        var relative = Path.GetRelativePath(rootFull, targetFull);
        var current = rootFull;
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsLinkOrUnsafe(current))
                return true;
        }

        return false;
    }

    private static bool StrictlyWithin(string root, string path)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var pathFull = Path.GetFullPath(path);
        return PathSafety.IsWithin(rootFull, pathFull)
            && !string.Equals(rootFull, pathFull, PathComparison);
    }

    private static bool EntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return IsLinkEntry(path);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return true;
        }
    }

    private static bool IsLinkOrUnsafe(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return IsLinkEntry(path);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return true;
        }

        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            return true;
        return IsLinkEntry(path);
    }

    private static bool IsLinkEntry(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
                return true;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
        }

        try
        {
            return new DirectoryInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or ArgumentException
                or NotSupportedException)
        {
            return false;
        }
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static SurfaceEditException Refusal(string message) =>
        new(SurfaceErrorCodes.SurfaceEditRejected, message);
}
