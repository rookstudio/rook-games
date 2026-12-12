using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>Reads and changes the local mods a Hytale instance loads from `UserData/Mods`. Hytale
/// enables mods per world in-game, so this surface never invents a global enabled flag.</summary>
public sealed class HytaleMods(HytaleGame game)
{
    private const string DisabledSuffix = ".disabled";
    private static readonly string[] Extensions = [".jar", ".zip"];
    private readonly HytaleContentState _content = new(game.State);

    /// <summary>Lists files and folder mods in the instance's mods directory.</summary>
    public async Task<IReadOnlyList<HytaleModInfo>> ListAsync(
        string? instanceReference,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        return List(instance);
    }

    /// <summary>Lists the mods of an already-resolved instance; the content lock supplies catalog
    /// author/release metadata when the archive manifest declares none.</summary>
    public IReadOnlyList<HytaleModInfo> List(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        if (!Directory.Exists(mods))
            return [];
        var locked = _content.Read(instance.Id).Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.FileName))
            .GroupBy(entry => entry.FileName, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var result = new List<HytaleModInfo>();
        foreach (var file in Directory.EnumerateFiles(mods).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            var logical = name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase)
                ? name[..^DisabledSuffix.Length]
                : name;
            if (Extensions.Contains(Path.GetExtension(logical), StringComparer.OrdinalIgnoreCase))
                result.Add(Read(file, "file", locked.GetValueOrDefault(logical)));
        }
        foreach (var directory in Directory.EnumerateDirectories(mods).Order(StringComparer.Ordinal))
        {
            if (HasManifest(directory))
            {
                result.Add(Read(
                    directory,
                    "directory",
                    locked.GetValueOrDefault(Path.GetFileName(
                        Path.TrimEndingDirectorySeparator(directory)))));
            }
        }
        return result;
    }

    /// <summary>Counts files and folder mods without parsing a mod manifest. Status uses this so
    /// a large mod directory cannot turn the game page into a manifest scan.</summary>
    public int Count(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        if (!Directory.Exists(mods))
            return 0;
        try
        {
            var files = Directory.EnumerateFiles(mods).Count();
            var directories = Directory.EnumerateDirectories(mods)
                .Count(HasManifest);
            return files + directories;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Copies one local `.jar` or `.zip` into the instance's mods directory.</summary>
    public async Task<HytaleModInfo> AddAsync(
        string? instanceReference,
        string sourcePath,
        bool allowWrite,
        CancellationToken ct = default)
    {
        if (!allowWrite)
        {
            throw new HytaleException(
                "Adding a mod writes into the instance's UserData/Mods; re-run with --allow-write.");
        }
        var source = Path.GetFullPath(sourcePath);
        if (!File.Exists(source))
            throw new HytaleException($"Mod file '{source}' does not exist.");
        var extension = Path.GetExtension(source);
        if (!Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new HytaleException(
                $"'{source}' is not a .jar or .zip mod archive. Hytale asset packs may be folders; "
                + "place those in UserData/Mods yourself.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        Directory.CreateDirectory(mods);
        var destination = Path.Combine(mods, Path.GetFileName(source));
        if (File.Exists(destination))
            throw new HytaleException($"A mod file named '{Path.GetFileName(source)}' exists.");
        File.Copy(source, destination, overwrite: false);
        ct.ThrowIfCancellationRequested();
        return Read(destination, "file");
    }

    /// <summary>Deletes one file directly inside the instance's mods directory.</summary>
    public async Task<bool> RemoveAsync(
        string? instanceReference,
        string file,
        bool confirmed,
        CancellationToken ct = default)
    {
        if (!confirmed)
            throw new HytaleException("Removing a mod deletes a file; re-run with --yes.");
        var name = Path.GetFileName(file);
        if (!string.Equals(name, file, StringComparison.Ordinal)
            || name is "." or ".."
            || name.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0
            || !Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
        {
            throw new HytaleException(
                $"'{file}' is not a .jar or .zip file name inside UserData/Mods.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        if (await game.Deployment.TryRemoveManagedAsync(instance.Id, name, ct).ConfigureAwait(false))
            return true;

        var mods = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(HytaleLayout.Mods(instance.UserDataDirectory)));
        var path = Path.Combine(mods, name);
        if (!string.Equals(
            Path.GetDirectoryName(path),
            mods,
            StringComparison.Ordinal))
        {
            throw new HytaleException($"'{name}' is outside '{mods}'.");
        }
        if (!File.Exists(path))
            throw new HytaleException($"No mod file '{name}' in '{mods}'.");
        File.Delete(path);
        return true;
    }

    private static HytaleModInfo Read(
        string path,
        string kind,
        HytaleContentEntry? locked = null)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var enabled = !name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
        var logical = enabled ? name : name[..^DisabledSuffix.Length];
        var info = new FileInfo(path);
        var directory = kind == "directory" ? new DirectoryInfo(path) : null;
        var modified = info.Exists
            ? new DateTimeOffset(info.LastWriteTimeUtc)
            : directory is not null && directory.Exists
                ? new DateTimeOffset(directory.LastWriteTimeUtc)
                : (DateTimeOffset?)null;
        long? size = info.Exists ? info.Length : null;
        var manifest = TryReadManifest(path);
        var fallback = logical;
        return new HytaleModInfo(
            name,
            manifest?.Name ?? fallback,
            manifest?.Id ?? fallback,
            manifest?.Version ?? string.Empty,
            kind,
            size,
            modified,
            manifest is not null,
            manifest?.DependencyIds ?? [])
        {
            Enabled = enabled,
            Author = manifest?.Author ?? locked?.Author,
            ReleaseType = manifest?.ReleaseType ?? locked?.ReleaseType,
        };
    }

    private static ModManifest? TryReadManifest(string path) =>
        Directory.Exists(path)
            ? ModManifestReader.TryReadDirectory(path)
            : ModManifestReader.TryReadArchive(path);

    private static bool HasManifest(string directory) =>
        ModManifestReader.HasManifest(directory);
}

/// <summary>Lists the local worlds a Hytale instance owns. World settings and mods are changed
/// in-game; this surface never rewrites a save.</summary>
public sealed class HytaleWorlds(HytaleGame game)
{
    /// <summary>Lists directories under `UserData/Saves`.</summary>
    public async Task<IReadOnlyList<HytaleWorldInfo>> ListAsync(
        string? instanceReference,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        return List(instance);
    }

    /// <summary>Counts save directories without measuring their contents. Status uses this so a
    /// large save tree cannot make the game page walk every file.</summary>
    public int Count(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Directories(instance).Length;
    }

    /// <summary>Lists world metadata without a recursive size scan. This is the status-safe view;
    /// <see cref="List"/> remains the full view for <c>worlds list</c> and <c>worlds show</c>.</summary>
    public IReadOnlyList<HytaleWorldInfo> ListMetadata(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Directories(instance)
            .Select(directory =>
            {
                var info = new DirectoryInfo(directory);
                return new HytaleWorldInfo(
                    info.Name,
                    info.FullName,
                    new DateTimeOffset(info.LastWriteTimeUtc),
                    Preview(directory));
            })
            .ToArray();
    }

    /// <summary>Lists the worlds of an already-resolved instance without reading state again.</summary>
    public IReadOnlyList<HytaleWorldInfo> List(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return ListMetadata(instance)
            .Select(world => world with { SizeBytes = Size(world.Path) })
            .ToArray();
    }

    /// <summary>Reads one world by exact folder name, including its measured size and preview.
    /// The name is a direct child of <c>UserData/Saves</c>; a separator or link is refused.</summary>
    public async Task<HytaleWorldInfo> ShowAsync(
        string? instanceReference,
        string name,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var path = ResolvePath(instance, name);
        var info = new DirectoryInfo(path);
        return new HytaleWorldInfo(
            info.Name,
            info.FullName,
            new DateTimeOffset(info.LastWriteTimeUtc),
            Preview(path),
            Size(path));
    }

    /// <summary>Deletes one world after explicit confirmation. It refuses while the client is
    /// running because Hytale may still be writing the save. It never follows a link out of
    /// <c>UserData/Saves</c>.</summary>
    public async Task<HytaleWorldInfo> DeleteAsync(
        string? instanceReference,
        string name,
        bool confirmed,
        CancellationToken ct = default)
    {
        if (!confirmed)
        {
            throw new HytaleException(
                "Deleting a Hytale world removes its save folder permanently; re-run with --yes.");
        }

        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        if (await game.IsInstanceRunningAsync(instance.Id, ct).ConfigureAwait(false))
        {
            throw new HytaleException(
                $"Hytale instance '{instance.Name}' is running; close the client before deleting "
                + "a world.");
        }

        var path = ResolvePath(instance, name);
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new HytaleException(
                $"The Hytale world '{name}' is a link, not a save folder; refusing to delete it.");
        }

        var info = new DirectoryInfo(path);
        var world = new HytaleWorldInfo(
            info.Name,
            info.FullName,
            new DateTimeOffset(info.LastWriteTimeUtc),
            Preview(path),
            Size(path));
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new HytaleException(
                $"The Hytale world '{name}' could not be deleted: {exception.Message}", exception);
        }

        return world;
    }

    private static string ResolvePath(HytaleInstance instance, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (trimmed is "." or ".."
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || trimmed.Contains(Path.DirectorySeparatorChar)
            || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            throw new HytaleException($"'{name}' is not a Hytale world folder name.");
        }

        var saves = Path.GetFullPath(HytaleLayout.Saves(instance.UserDataDirectory));
        var path = Path.GetFullPath(Path.Combine(saves, trimmed));
        var parent = Path.GetDirectoryName(path);
        if (parent is null
            || !string.Equals(
                Path.TrimEndingDirectorySeparator(parent),
                Path.TrimEndingDirectorySeparator(saves),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
        {
            throw new HytaleException($"'{name}' does not name a Hytale world under '{saves}'.");
        }

        if (!Directory.Exists(path))
        {
            throw new HytaleException(
                $"Hytale world '{name}' does not exist under '{saves}'. Run: rl hytale worlds list");
        }

        return path;
    }

    private static string[] Directories(HytaleInstance instance)
    {
        var saves = HytaleLayout.Saves(instance.UserDataDirectory);
        if (!Directory.Exists(saves))
            return [];
        try
        {
            return Directory.EnumerateDirectories(saves)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string? Preview(string directory)
    {
        foreach (var name in new[] { "preview.png", "Preview.png" })
        {
            var path = Path.Combine(directory, name);
            try
            {
                var file = new FileInfo(path);
                if (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) == 0)
                    return file.FullName;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    private static long? Size(string directory)
    {
        try
        {
            long total = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MaxRecursionDepth = 32,
            };
            foreach (var file in Directory.EnumerateFiles(directory, "*", options))
            {
                try
                {
                    total = checked(total + new FileInfo(file).Length);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException
                    or OverflowException)
                {
                    return total;
                }
            }

            return total;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>Splits a quoted `--args` value into client argument tokens without a shell. Quotes
/// group whitespace; a backslash escapes the next character outside single quotes.</summary>
public static class HytaleArguments
{
    /// <summary>Splits one command-line option value into tokens.</summary>
    public static IReadOnlyList<string> Split(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        var hasToken = false;
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character == '\\' && !inSingle && index + 1 < value.Length)
            {
                current.Append(value[++index]);
                hasToken = true;
                continue;
            }
            if (character == '"' && !inSingle)
            {
                inDouble = !inDouble;
                hasToken = true;
                continue;
            }
            if (character == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                hasToken = true;
                continue;
            }
            if (char.IsWhiteSpace(character) && !inSingle && !inDouble)
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                continue;
            }
            current.Append(character);
            hasToken = true;
        }

        if (inSingle || inDouble)
            throw new HytaleException("The --args value has an unterminated quote.");
        if (hasToken)
            tokens.Add(current.ToString());
        return tokens;
    }
}
