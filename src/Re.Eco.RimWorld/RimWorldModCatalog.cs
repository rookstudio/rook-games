using System.Globalization;
using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>Discovers official content, local mods and already-downloaded Workshop items, then
/// marks the active set from <c>ModsConfig.xml</c> case-insensitively while keeping each mod's
/// canonical package-id spelling.</summary>
public static class RimWorldModCatalog
{
    /// <summary>Official content directory names in the order RimWorld expects them to load.</summary>
    public static readonly IReadOnlyList<string> OfficialContentOrder =
        ["Core", "Royalty", "Ideology", "Biotech", "Anomaly", "Odyssey"];

    /// <summary>Scans every mod source below an install. An absent game directory yields an empty
    /// catalog; a single malformed mod is reported and skipped.</summary>
    public static RimWorldCatalogResult Scan(
        string? gameDir,
        SteamEnvironment? steam = null,
        IReadOnlyCollection<string>? activePackageIds = null)
    {
        var mods = new List<RimWorldMod>();
        var issues = new List<RimWorldDiagnostic>();
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
        {
            ScanOfficial(gameDir, mods, issues);
            ScanLocal(gameDir, mods, issues);
        }
        ScanWorkshop(steam, mods, issues);

        var active = (activePackageIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (active.Count > 0)
        {
            var installed = mods
                .Select(mod => mod.PackageId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var missing in active.Where(id => !installed.Contains(id)).Order(StringComparer.Ordinal))
            {
                issues.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.MissingActiveMod,
                    $"Active mod '{missing}' is not installed under the game's Data or Mods folders "
                    + "and is not present in Workshop content.",
                    missing));
            }
        }

        var duplicates = new List<RimWorldDuplicate>();
        foreach (var group in mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var paths = group.Select(mod => mod.Path).Order(StringComparer.Ordinal).ToArray();
            duplicates.Add(new RimWorldDuplicate(group.First().PackageId, paths));
            issues.Add(RimWorldDiagnostic.Error(
                RimWorldDiagnosticCodes.DuplicatePackageId,
                $"Package id '{group.First().PackageId}' is installed more than once: "
                + string.Join(", ", paths),
                group.First().PackageId,
                paths));
        }

        var marked = mods.Select(mod => mod with
        {
            Active = active.Contains(mod.PackageId),
        }).ToArray();
        return new RimWorldCatalogResult(marked, issues, duplicates);
    }

    private static void ScanOfficial(
        string gameDir,
        List<RimWorldMod> mods,
        List<RimWorldDiagnostic> issues)
    {
        var data = Path.Combine(gameDir, "Data");
        if (!Directory.Exists(data))
            return;
        foreach (var name in OfficialContentOrder)
        {
            var root = Path.Combine(data, name);
            if (!File.Exists(Path.Combine(root, RimWorldAboutReader.AboutRelativePath)))
                continue;
            Add(root, RimWorldModSource.Official, null, mods, issues);
        }
    }

    private static void ScanLocal(
        string gameDir,
        List<RimWorldMod> mods,
        List<RimWorldDiagnostic> issues)
    {
        var modsRoot = Path.Combine(gameDir, "Mods");
        if (!Directory.Exists(modsRoot))
            return;
        foreach (var directory in Directory.GetDirectories(modsRoot)
            .Order(StringComparer.Ordinal))
        {
            if (File.Exists(Path.Combine(directory, RimWorldAboutReader.AboutRelativePath)))
            {
                Add(directory, RimWorldModSource.Local, null, mods, issues);
                continue;
            }
            var nested = Directory.GetDirectories(directory)
                .Where(child => File.Exists(Path.Combine(
                    child, RimWorldAboutReader.AboutRelativePath)))
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (nested.Length == 0)
            {
                issues.Add(RimWorldDiagnostic.Error(
                    RimWorldDiagnosticCodes.MissingAbout,
                    $"Mod folder {directory} has no About/About.xml and was skipped.",
                    paths: [directory]));
                continue;
            }
            foreach (var child in nested)
                Add(child, RimWorldModSource.Local, null, mods, issues);
        }
    }

    private static void ScanWorkshop(
        SteamEnvironment? steam,
        List<RimWorldMod> mods,
        List<RimWorldDiagnostic> issues)
    {
        if (steam is null)
            return;
        foreach (var content in steam.WorkshopContents(RimWorldDiscovery.SteamAppId))
        {
            foreach (var item in Directory.GetDirectories(content).Order(StringComparer.Ordinal))
            {
                var about = Path.Combine(item, RimWorldAboutReader.AboutRelativePath);
                var publishedFile = Path.Combine(item, "PublishedFileId.txt");
                var hasPublishedFile = File.Exists(publishedFile);
                if (!File.Exists(about))
                {
                    if (hasPublishedFile)
                    {
                        issues.Add(RimWorldDiagnostic.Error(
                            RimWorldDiagnosticCodes.MissingAbout,
                            $"Workshop item {item} has PublishedFileId.txt but no About/About.xml and "
                            + "was skipped.",
                            paths: [item]));
                    }
                    continue;
                }
                ulong? id = null;
                if (hasPublishedFile)
                {
                    var text = File.ReadAllText(publishedFile).Trim();
                    if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                        id = parsed;
                }
                Add(item, RimWorldModSource.Workshop, id, mods, issues);
            }
        }
    }

    private static void Add(
        string root,
        RimWorldModSource source,
        ulong? publishedFileId,
        List<RimWorldMod> mods,
        List<RimWorldDiagnostic> issues)
    {
        var parsed = RimWorldAboutReader.Read(root);
        if (parsed.Issue is not null)
        {
            issues.Add(parsed.Issue);
            return;
        }
        var about = parsed.About!;
        mods.Add(new RimWorldMod(
            about.Name,
            about.Author,
            about.PackageId,
            about.ModVersion,
            about.SupportedVersions,
            about.Dependencies,
            about.LoadAfter,
            about.LoadBefore,
            about.ForceLoadAfter,
            about.ForceLoadBefore,
            about.IncompatibleWith,
            source,
            Path.GetFullPath(root),
            publishedFileId));
    }
}
