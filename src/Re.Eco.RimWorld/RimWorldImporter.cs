using System.IO.Compression;

namespace Re.Eco.RimWorld;

/// <summary>Copies a mod directory or extracts a mod archive into the game's <c>Mods</c> folder.
/// A wrapper directory is allowed, the About file is validated before the target is committed, an
/// existing target is never overwritten, and archive entries may not escape the target or be links.</summary>
public sealed class RimWorldModImporter(string modsDirectory)
{
    /// <summary>The destination <c>Mods</c> directory.</summary>
    public string ModsDirectory { get; } = System.IO.Path.GetFullPath(modsDirectory);

    /// <summary>Imports a directory or a <c>.zip</c> archive.</summary>
    public RimWorldImportResult Import(string source, string? name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var fullSource = System.IO.Path.GetFullPath(source);
        if (Directory.Exists(fullSource))
            return ImportDirectory(fullSource, name);
        if (File.Exists(fullSource)
            && string.Equals(System.IO.Path.GetExtension(fullSource), ".zip", StringComparison.OrdinalIgnoreCase))
            return ImportZip(fullSource, name);
        throw new InvalidOperationException(
            $"{fullSource} is neither a directory nor a .zip archive. Point the command at an "
            + "unpacked mod folder or a downloaded archive.");
    }

    private RimWorldImportResult ImportDirectory(string source, string? name)
    {
        var root = LocateDirectoryRoot(source);
        var parsed = RimWorldAboutReader.Read(root);
        if (parsed.Issue is not null)
            throw new InvalidOperationException(parsed.Issue.Message);
        var about = parsed.About!;
        var directoryName = TargetName(name, about);
        var target = System.IO.Path.Combine(ModsDirectory, directoryName);
        if (Directory.Exists(target) || File.Exists(target))
        {
            throw new InvalidOperationException(
                $"A mod already exists at {target}. Remove it first or pass --name with a new "
                + "directory name.");
        }
        System.IO.Directory.CreateDirectory(ModsDirectory);
        var temp = System.IO.Path.Combine(ModsDirectory, ".import-" + Guid.NewGuid().ToString("n"));
        try
        {
            CopyDirectory(root, temp);
            System.IO.Directory.Move(temp, target);
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
        return new RimWorldImportResult(source, target, about.PackageId, about.Name, Extracted: false);
    }

    private RimWorldImportResult ImportZip(string source, string? name)
    {
        using var archive = ZipFile.OpenRead(source);
        var entries = new List<(ZipArchiveEntry Entry, string Relative)>();
        foreach (var entry in archive.Entries)
        {
            var relative = NormalizeEntry(entry);
            if (relative is null)
                continue;
            entries.Add((entry, relative));
        }

        var roots = entries
            .Where(item => item.Relative.EndsWith(
                "About/About.xml", StringComparison.OrdinalIgnoreCase))
            .Select(item => RootPrefix(item.Relative))
            .Where(prefix => prefix.Length == 0 || prefix.Count(character => character == '/') <= 1)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (roots.Length == 0)
        {
            throw new InvalidOperationException(
                $"{source} does not contain an About/About.xml mod root.");
        }
        if (roots.Length > 1)
        {
            throw new InvalidOperationException(
                $"{source} contains more than one mod root ({string.Join(", ", roots)}). "
                + "Extract one mod at a time.");
        }

        var prefix = roots[0];
        System.IO.Directory.CreateDirectory(ModsDirectory);
        var temp = System.IO.Path.Combine(ModsDirectory, ".import-" + Guid.NewGuid().ToString("n"));
        try
        {
            System.IO.Directory.CreateDirectory(temp);
            foreach (var (entry, relative) in entries)
            {
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    continue;
                var remainder = RelativeToRoot(relative, prefix);
                if (remainder is null)
                    continue;
                var destination = System.IO.Path.GetFullPath(
                    System.IO.Path.Combine(temp, remainder));
                if (!destination.StartsWith(
                        temp + System.IO.Path.DirectorySeparatorChar,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"Archive entry '{entry.FullName}' escapes the mod directory.");
                }
                var directory = System.IO.Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(directory))
                    System.IO.Directory.CreateDirectory(directory);
                entry.ExtractToFile(destination, overwrite: false);
            }

            var parsed = RimWorldAboutReader.Read(temp);
            if (parsed.Issue is not null)
                throw new InvalidOperationException(parsed.Issue.Message);
            var about = parsed.About!;
            var directoryName = TargetName(name, about);
            var target = System.IO.Path.Combine(ModsDirectory, directoryName);
            if (System.IO.Directory.Exists(target) || File.Exists(target))
            {
                throw new InvalidOperationException(
                    $"A mod already exists at {target}. Remove it first or pass --name with a new "
                    + "directory name.");
            }
            System.IO.Directory.Move(temp, target);
            return new RimWorldImportResult(source, target, about.PackageId, about.Name, Extracted: true);
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
    }

    private static string LocateDirectoryRoot(string source)
    {
        if (HasAbout(source))
            return source;
        var children = System.IO.Directory.EnumerateDirectories(source)
            .Where(HasAbout)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (children.Length == 1)
            return children[0];
        if (children.Length > 1)
        {
            throw new InvalidOperationException(
                $"{source} contains more than one mod root ({string.Join(", ", children)}). "
                + "Point the command at the mod folder itself.");
        }
        var grandchildren = System.IO.Directory.EnumerateDirectories(source)
            .SelectMany(System.IO.Directory.EnumerateDirectories)
            .Where(HasAbout)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return grandchildren.Length switch
        {
            1 => grandchildren[0],
            0 => throw new InvalidOperationException(
                $"{source} does not contain an About/About.xml mod root."),
            _ => throw new InvalidOperationException(
                $"{source} contains more than one mod root ({string.Join(", ", grandchildren)}). "
                + "Point the command at the mod folder itself."),
        };
    }

    private static bool HasAbout(string root) =>
        File.Exists(System.IO.Path.Combine(root, RimWorldAboutReader.AboutRelativePath));

    private static string TargetName(string? explicitName, RimWorldAbout about)
    {
        if (!string.IsNullOrWhiteSpace(explicitName))
            return RimWorldNames.RequireModDirectoryName(explicitName);
        var candidate = about.Name;
        if (!RimWorldNames.IsSafeFileStem(candidate))
        {
            candidate = new string(candidate
                .Select(character => char.IsLetterOrDigit(character)
                    || character is ' ' or '.' or '-' or '_' or '(' or ')' or '+'
                    || character > 127
                        ? character
                        : '-')
                .ToArray())
                .Trim(' ', '.', '-');
        }
        return RimWorldNames.IsSafeFileStem(candidate) ? candidate : about.PackageId;
    }

    /// <summary>Normalizes an archive path and rejects absolute, traversal, and link entries.</summary>
    private static string? NormalizeEntry(ZipArchiveEntry entry)
    {
        var raw = entry.FullName.Replace('\\', '/');
        if (raw.Length == 0)
            return null;
        if (raw.StartsWith('/') || raw.StartsWith('~') || HasDrivePrefix(raw))
        {
            throw new InvalidOperationException(
                $"Archive entry '{entry.FullName}' is an absolute path and was rejected.");
        }
        var isLink = ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;
        if (isLink && !raw.EndsWith('/'))
        {
            throw new InvalidOperationException(
                $"Archive entry '{entry.FullName}' is a symbolic link and was rejected.");
        }
        var segments = raw.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(segment => segment == ".."))
        {
            throw new InvalidOperationException(
                $"Archive entry '{entry.FullName}' contains '..' and was rejected.");
        }
        return string.Join('/', segments.Where(segment => segment != "."));
    }

    private static bool HasDrivePrefix(string path) =>
        path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':';

    private static string RootPrefix(string relative)
    {
        const string about = "About/About.xml";
        if (string.Equals(relative, about, StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        var index = relative.Length - about.Length;
        return relative[..index].TrimEnd('/');
    }

    private static string? RelativeToRoot(string relative, string prefix)
    {
        if (prefix.Length == 0)
            return relative;
        var marker = prefix + "/";
        return relative.StartsWith(marker, StringComparison.Ordinal)
            ? relative[marker.Length..]
            : null;
    }

    private static void CopyDirectory(string source, string destination)
    {
        System.IO.Directory.CreateDirectory(destination);
        foreach (var file in System.IO.Directory.EnumerateFiles(source))
        {
            File.Copy(file, System.IO.Path.Combine(destination, System.IO.Path.GetFileName(file)));
        }
        foreach (var directory in System.IO.Directory.EnumerateDirectories(source))
        {
            CopyDirectory(
                directory,
                System.IO.Path.Combine(destination, System.IO.Path.GetFileName(directory)));
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (System.IO.Directory.Exists(path))
                System.IO.Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A leftover staging directory is harmless and can be removed manually.
        }
    }
}
