using System.Xml;
using System.Xml.Linq;

namespace Re.Eco.RimWorld;

/// <summary>One folder <c>LoadFolders.xml</c> selects for the running game version. Conditions are
/// evaluated against the active package ids, so a diagnostic describes the folders RimWorld would
/// actually read rather than a raw list of every possible folder.</summary>
public sealed record RimWorldLoadFolder(
    string Folder,
    IReadOnlyList<string> IfModActive,
    IReadOnlyList<string> IfModNotActive,
    IReadOnlyList<string> IfModActiveAll);

/// <summary>The result of reading a mod's <c>LoadFolders.xml</c> for one game version.</summary>
public sealed record RimWorldLoadFoldersResult(
    bool HasFile,
    bool MatchedVersion,
    IReadOnlyList<string> Folders,
    IReadOnlyList<string> MissingFolders,
    string? Issue)
{
    /// <summary>The mod has no <c>LoadFolders.xml</c>, so RimWorld's default versioned folder rules
    /// apply and there is nothing to diagnose.</summary>
    public static RimWorldLoadFoldersResult None { get; } =
        new(false, true, [], [], null);
}

/// <summary>Reads RimWorld 1.5+ <c>LoadFolders.xml</c>. A file with no <c>v{major.minor}</c> entry
/// means the mod contributes no versioned content under the running game, which top mod managers
/// treat as a warning rather than silently loading a half-empty mod.</summary>
public static class RimWorldLoadFolders
{
    /// <summary>The file name at a mod root.</summary>
    public const string FileName = "LoadFolders.xml";

    /// <summary>Reads one mod's load folders for a game version and active package ids.</summary>
    public static RimWorldLoadFoldersResult Read(
        string modRoot,
        string? gameVersion,
        IReadOnlyCollection<string>? activePackageIds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var path = Path.Combine(modRoot, FileName);
        if (!File.Exists(path))
            return RimWorldLoadFoldersResult.None;

        XDocument document;
        try
        {
            document = XDocument.Load(path, LoadOptions.None);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or XmlException)
        {
            return new RimWorldLoadFoldersResult(
                true, false, [], [],
                $"Cannot read {path}: {exception.Message}");
        }

        var root = document.Root;
        if (root is null
            || !string.Equals(root.Name.LocalName, "loadFolders", StringComparison.OrdinalIgnoreCase))
        {
            return new RimWorldLoadFoldersResult(
                true, false, [], [],
                $"{path} is not a RimWorld LoadFolders file.");
        }

        var version = VersionKey(gameVersion);
        if (version is null)
        {
            // Without a known game version, report that the file exists but no selection can be
            // evaluated. The caller only uses this as a diagnostic, never as a write decision.
            return new RimWorldLoadFoldersResult(true, true, [], [], null);
        }

        var entry = root.Elements().FirstOrDefault(element =>
            string.Equals(element.Name.LocalName, version, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return new RimWorldLoadFoldersResult(true, false, [], [], null);

        var active = (activePackageIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = new List<string>();
        var missing = new List<string>();
        foreach (var item in entry.Elements()
            .Where(element => string.Equals(
                element.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase)))
        {
            if (!ConditionsPass(item, active))
                continue;
            var folder = item.Value.Trim();
            if (folder is not "/" and not ".")
            {
                if (folder.Length == 0 || !IsSafeRelativeFolder(folder))
                    continue;
            }
            folders.Add(folder);
            var resolved = folder is "/" or "."
                ? modRoot
                : Path.Combine(modRoot, folder.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(resolved))
                missing.Add(folder);
        }

        return new RimWorldLoadFoldersResult(true, true, folders, missing, null);
    }

    /// <summary>Every item condition must pass, matching RimWorld's own AND between attributes.</summary>
    private static bool ConditionsPass(XElement item, HashSet<string> active)
    {
        foreach (var attribute in item.Attributes())
        {
            var ids = attribute.Value
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(id => id.Length > 0)
                .ToArray();
            if (ids.Length == 0)
                continue;
            var matches = ids.Count(active.Contains);
            var pass = attribute.Name.LocalName switch
            {
                "IfModActive" => matches > 0,
                "IfModNotActive" => matches == 0,
                "IfModActiveAll" => matches == ids.Length,
                _ => true,
            };
            if (!pass)
                return false;
        }
        return true;
    }

    private static string? VersionKey(string? gameVersion)
    {
        if (string.IsNullOrWhiteSpace(gameVersion))
            return null;
        var parts = gameVersion.Trim().Split('.');
        return parts.Length >= 2 ? $"v{parts[0]}.{parts[1]}" : null;
    }

    /// <summary>Refuses a folder that is absolute, escapes the mod root or is empty. The game itself
    /// would not read such a folder, so a diagnostic must not present it as content.</summary>
    private static bool IsSafeRelativeFolder(string folder)
    {
        if (folder.StartsWith('/') || folder.StartsWith('\\') || Path.IsPathRooted(folder))
            return false;
        return folder.Split('/', '\\').All(segment => segment is not ".." && segment.Length > 0);
    }
}
