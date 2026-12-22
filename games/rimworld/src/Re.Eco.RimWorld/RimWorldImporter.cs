using Re.GameKit;

namespace Re.Eco.RimWorld;

/// <summary>Copies a mod directory or extracts a mod archive into the game's <c>Mods</c> folder.
/// A wrapper directory is allowed, the About file is validated before the target is committed, an
/// existing target is never overwritten, and archive entries may not escape the target or be links.</summary>
public sealed class RimWorldModImporter(string modsDirectory, string? workRoot = null)
{
    /// <summary>The destination <c>Mods</c> directory.</summary>
    public string ModsDirectory { get; } = System.IO.Path.GetFullPath(modsDirectory);

    private string WorkRoot { get; } = string.IsNullOrWhiteSpace(workRoot)
        ? System.IO.Path.GetTempPath()
        : System.IO.Path.GetFullPath(workRoot);

    private string Temporary(string label) =>
        System.IO.Path.Combine(
            WorkRoot,
            $"rook-rimworld-{label}-" + Guid.NewGuid().ToString("n"));

    /// <summary>Imports a directory or a <c>.zip</c> archive. <paramref name="zipArchive"/> lets a
    /// caller confirm a host-staged private copy is an archive even when its synthetic file name has
    /// no <c>.zip</c> extension.</summary>
    public RimWorldImportResult Import(string source, string? name, bool? zipArchive = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        var fullSource = System.IO.Path.GetFullPath(source);
        if (Directory.Exists(fullSource))
            return ImportDirectory(fullSource, name);
        var archive = zipArchive ?? string.Equals(
            System.IO.Path.GetExtension(fullSource), ".zip", StringComparison.OrdinalIgnoreCase);
        if (File.Exists(fullSource) && archive)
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
        var temp = Temporary("import");
        try
        {
            CopyDirectory(root, temp);
            System.IO.Directory.CreateDirectory(ModsDirectory);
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
        var temp = Temporary("import");
        try
        {
            System.IO.Directory.CreateDirectory(temp);
            try
            {
                Archives.Extract(source, temp, new ArchiveLimits
                {
                    MaxEntries = 4096,
                    MaxEntryBytes = 256L * 1024 * 1024,
                    MaxTotalBytes = 1024L * 1024 * 1024,
                });
            }
            catch (Exception exception) when (exception is PathSafetyException
                or ArchiveLimitException)
            {
                throw new InvalidOperationException(exception.Message, exception);
            }

            var roots = System.IO.Directory
                .EnumerateFiles(temp, "About.xml", SearchOption.AllDirectories)
                .Where(file => string.Equals(
                    System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)),
                    "About",
                    StringComparison.OrdinalIgnoreCase))
                .Select(file => System.IO.Path.GetDirectoryName(
                    System.IO.Path.GetDirectoryName(file))!)
                .Select(root => System.IO.Path.GetRelativePath(temp, root))
                .Distinct(StringComparer.Ordinal)
                .Where(relative => relative == "."
                    || relative.Count(character => character == System.IO.Path.DirectorySeparatorChar) <= 1)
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

            var root = roots[0] == "."
                ? temp
                : System.IO.Path.GetFullPath(System.IO.Path.Combine(temp, roots[0]));
            var parsed = RimWorldAboutReader.Read(root);
            if (parsed.Issue is not null)
                throw new InvalidOperationException(parsed.Issue.Message);
            var about = parsed.About!;
            var directoryName = TargetName(name, about);
            System.IO.Directory.CreateDirectory(ModsDirectory);
            var target = System.IO.Path.Combine(ModsDirectory, directoryName);
            if (System.IO.Directory.Exists(target) || File.Exists(target))
            {
                throw new InvalidOperationException(
                    $"A mod already exists at {target}. Remove it first or pass --name with a new "
                    + "directory name.");
            }

            System.IO.Directory.Move(root, target);
            return new RimWorldImportResult(source, target, about.PackageId, about.Name, Extracted: true);
        }
        catch
        {
            TryDeleteDirectory(temp);
            throw;
        }
        finally
        {
            TryDeleteDirectory(temp);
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
