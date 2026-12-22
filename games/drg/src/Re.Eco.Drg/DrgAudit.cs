using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>How serious one audit finding is.</summary>
public enum DrgIssueSeverity
{
    /// <summary>Useful context; the profile can still be applied.</summary>
    Info,

    /// <summary>The profile can be applied, but the mod may misbehave.</summary>
    Warning,

    /// <summary>The profile cannot be applied safely.</summary>
    Error,
}

/// <summary>One actionable finding about the active profile or one of its mods.</summary>
public sealed record DrgIssue(
    string Code,
    DrgIssueSeverity Severity,
    string Message,
    IReadOnlyList<string> Mods,
    string? Path = null,
    string? Fix = null);

/// <summary>One path claimed by more than one enabled mod. The first profile entry wins.</summary>
public sealed record DrgConflict(
    string Path,
    string Winner,
    IReadOnlyList<string> Losers)
{
    /// <summary>Every enabled mod that claims the path, winner first.</summary>
    public IReadOnlyList<string> Mods => [Winner, .. Losers];
}

/// <summary>Per-mod facts gathered from the pak index without extracting the pak.</summary>
public sealed record DrgModAudit(
    string Name,
    bool Enabled,
    int Order,
    long Size,
    string Sha256,
    string PakVersion,
    int Entries,
    int Assets,
    int ShaderFiles,
    int NonAssetFiles,
    int SplitPairs,
    bool HasAssetRegistry,
    int BaseOverrides,
    int Conflicts,
    int Issues)
{
    /// <summary>True when the pak contributed at least one game asset.</summary>
    public bool HasAssets => Assets > 0;
}

/// <summary>The complete profile audit: per-mod facts, path conflicts, and flat findings.</summary>
public sealed record DrgAuditReport(
    string Profile,
    IReadOnlyList<DrgModAudit> Mods,
    IReadOnlyList<DrgConflict> Conflicts,
    IReadOnlyList<DrgIssue> Issues)
{
    /// <summary>Errors that should block an apply.</summary>
    public int ErrorCount => Issues.Count(issue => issue.Severity == DrgIssueSeverity.Error);

    /// <summary>Warnings that deserve attention but do not block an apply.</summary>
    public int WarningCount => Issues.Count(issue => issue.Severity == DrgIssueSeverity.Warning);

    /// <summary>Informational findings.</summary>
    public int InfoCount => Issues.Count(issue => issue.Severity == DrgIssueSeverity.Info);

    /// <summary>True when the profile has no errors.</summary>
    public bool Healthy => ErrorCount == 0;

    /// <summary>True when no finding is above informational.</summary>
    public bool Clean => ErrorCount == 0 && WarningCount == 0;

    /// <summary>The most severe issue, for a compact status line.</summary>
    public DrgIssue? Worst => Issues
        .OrderByDescending(issue => issue.Severity)
        .FirstOrDefault();
}

/// <summary>Reads the active profile and its paks without modifying anything. The fast pass uses
/// only pak indexes; the deep pass also hashes library files and compares mod assets with the game
/// pak. The checks cover the external integration's lint set plus path-case, base-pak and library-integrity
/// checks that matter to an offline manager.</summary>
public static class DrgAudit
{
    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".uexp",
        ".uasset",
        ".umap",
        ".ubulk",
        ".ufont",
        ".locres",
        ".ushaderbytecode",
    };

    private static readonly HashSet<string> ConflictWhitelist = new(StringComparer.OrdinalIgnoreCase)
    {
        "FSD/Content/_Interop",
    };

    /// <summary>Audits one profile. With <paramref name="deep"/> false, no file content is read
    /// beyond pak indexes; with true, library hashes and base-asset equality are checked. A shallow
    /// report is cached against the profile's mod order and every library file's size/timestamp:
    /// the pak indexes are still parsed after any change, but a status surface that runs on every
    /// command does not reopen 18 unchanged paks each time. Deep verification never uses the cache.</summary>
    public static async Task<DrgAuditReport> AnalyzeAsync(
        DrgLayout layout,
        IDrgPakCodec? codec,
        DrgProfileDocument document,
        bool includeBase = false,
        bool deep = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(document);
        var resolved = DrgPak.RequireCodec(codec);
        var cachePath = deep
            ? null
            : AuditCachePath(layout, document, includeBase);
        if (cachePath is not null && TryReadAuditCache(cachePath, document.Name, out var cached))
            return cached!;

        var report = await AnalyzeCoreAsync(layout, resolved, document, includeBase, deep, ct)
            .ConfigureAwait(false);
        if (cachePath is not null)
            WriteAuditCache(cachePath, report);
        return report;
    }

    private static readonly JsonSerializerOptions AuditCacheJson = DrgAuditJsonContext.Default.Options;

    private static async Task<DrgAuditReport> AnalyzeCoreAsync(
        DrgLayout layout,
        IDrgPakCodec codec,
        DrgProfileDocument document,
        bool includeBase,
        bool deep,
        CancellationToken ct)
    {
        var issues = new List<DrgIssue>();
        var mods = new List<DrgModAudit>();
        var enabled = document.Mods.Where(mod => mod.Enabled).ToArray();
        var claims = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        using var scratch = DrgScratch.Create(layout, "audit");
        var work = scratch.EnsureDirectory("work");
        HashSet<string>? basePaths = null;
        Dictionary<string, string>? baseRaw = null;
        if (includeBase || deep)
        {
            var baseListing = await TryListBaseAsync(layout, codec, work, ct).ConfigureAwait(false);
            if (baseListing is not null)
            {
                try
                {
                    basePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    baseRaw = deep
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : null;
                    foreach (var raw in baseListing.Files)
                    {
                        var normalized = DrgPak.Normalize(raw, baseListing.MountPoint);
                        basePaths.Add(normalized);
                        baseRaw?.TryAdd(normalized, raw);
                    }
                }
                catch (DrgPakException)
                {
                    basePaths = null;
                    baseRaw = null;
                }
            }
        }

        for (var index = 0; index < document.Mods.Count; index++)
        {
            var mod = document.Mods[index];
            ct.ThrowIfCancellationRequested();
            var path = layout.LibraryFile(mod.Sha256);
            if (!File.Exists(path))
            {
                mods.Add(EmptyMod(mod, index));
                issues.Add(new DrgIssue(
                    "drg-library-missing",
                    DrgIssueSeverity.Error,
                    $"The library file for '{mod.Name}' is missing.",
                    [mod.Name],
                    path,
                    "Re-add the mod or run: rl drg mods update --allow-network"));
                continue;
            }

            var modIssues = 0;
            var conflictCount = 0;
            try
            {
                var listing = await DrgPak.ListInAsync(codec, path, work, ct).ConfigureAwait(false);
                if (deep && AtomicFile.Sha256File(path) != mod.Sha256)
                {
                    modIssues++;
                    issues.Add(new DrgIssue(
                        "drg-library-corrupt",
                        DrgIssueSeverity.Error,
                        $"The library file for '{mod.Name}' does not match its recorded SHA-256.",
                        [mod.Name],
                        path,
                        "Re-add or update the mod; the library file is corrupt."));
                }

                var files = listing.Files;
                var rawSet = files.ToHashSet(StringComparer.Ordinal);
                var casePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var paired = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                var assets = 0;
                var shaders = 0;
                var nonAssets = 0;
                var splitPairs = 0;
                var hasRegistry = false;
                var baseOverrides = 0;
                var comparisons = deep && baseRaw is not null
                    ? new List<(string ModRaw, string BaseRaw, string Normalized)>()
                    : null;

                foreach (var raw in files)
                {
                    ct.ThrowIfCancellationRequested();
                    string normalized;
                    try
                    {
                        normalized = DrgPak.Normalize(raw, listing.MountPoint);
                    }
                    catch (DrgPakException exception)
                    {
                        modIssues++;
                        issues.Add(new DrgIssue(
                            "drg-path-outside-game",
                            DrgIssueSeverity.Error,
                            $"{mod.Name}: {exception.Message}",
                            [mod.Name],
                            raw,
                            "Re-cook the mod with FSD/Engine content paths only."));
                        continue;
                    }

                    if (casePaths.TryGetValue(normalized, out var previous)
                        && !string.Equals(previous, normalized, StringComparison.Ordinal))
                    {
                        modIssues++;
                        issues.Add(new DrgIssue(
                            "drg-path-case-collision",
                            DrgIssueSeverity.Error,
                            $"{mod.Name} contains paths that differ only by case.",
                            [mod.Name],
                            normalized,
                            "Re-cook the mod with canonical path casing."));
                    }
                    else
                    {
                        casePaths[normalized] = normalized;
                    }

                    var extension = Path.GetExtension(normalized);
                    var name = Path.GetFileName(normalized);
                    if (name.Equals("AssetRegistry.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        hasRegistry = true;
                        issues.Add(new DrgIssue(
                            "drg-asset-registry",
                            DrgIssueSeverity.Info,
                            $"{mod.Name} ships an AssetRegistry.bin; Rook merges it into the game registry.",
                            [mod.Name],
                            normalized));
                        continue;
                    }
                    if (normalized.Equals(DrgLayout.MetaPath, StringComparison.Ordinal)
                        || normalized.StartsWith("Rook/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (extension.Equals(".ushaderbytecode", StringComparison.OrdinalIgnoreCase))
                    {
                        shaders++;
                        modIssues++;
                        issues.Add(new DrgIssue(
                            "drg-shader-file",
                            DrgIssueSeverity.Warning,
                            $"{mod.Name} contains shader bytecode, which can crash UE4 on load.",
                            [mod.Name],
                            normalized,
                            "Remove the shader file or ask the author to re-cook the mod."));
                    }
                    else if (!AssetExtensions.Contains(extension))
                    {
                        nonAssets++;
                        issues.Add(new DrgIssue(
                            "drg-non-asset-file",
                            DrgIssueSeverity.Info,
                            $"{mod.Name} ships a file the game does not mount as an asset; it is ignored.",
                            [mod.Name],
                            normalized,
                            "No action needed; remove it only if it was meant to be an asset."));
                    }
                    else if (extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".uexp", StringComparison.OrdinalIgnoreCase))
                    {
                        var stem = normalized[..^extension.Length];
                        if (!paired.TryGetValue(stem, out var exts))
                            paired[stem] = exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        exts.Add(extension.ToLowerInvariant());
                    }

                    if (extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase)
                        || extension.Equals(".umap", StringComparison.OrdinalIgnoreCase))
                        assets++;
                    if (basePaths is not null && basePaths.Contains(normalized))
                    {
                        baseOverrides++;
                        if (includeBase)
                        {
                            modIssues++;
                            issues.Add(new DrgIssue(
                                "drg-base-wins",
                                DrgIssueSeverity.Info,
                                $"{mod.Name} replaces a base-game asset; the base game wins by design.",
                                [mod.Name],
                                normalized,
                                "Rename the asset path if the change is meant to apply."));
                        }
                    }

                    if (mod.Enabled && !ConflictWhitelist.Any(prefix =>
                            normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
                    {
                        if (!claims.TryGetValue(normalized, out var owners))
                            claims[normalized] = owners = [];
                        if (!owners.Contains(mod.Name, StringComparer.Ordinal))
                            owners.Add(mod.Name);
                    }

                    if (comparisons is not null
                        && baseRaw is not null
                        && (extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase)
                            || extension.Equals(".uexp", StringComparison.OrdinalIgnoreCase)
                            || extension.Equals(".umap", StringComparison.OrdinalIgnoreCase)
                            || extension.Equals(".ubulk", StringComparison.OrdinalIgnoreCase))
                        && baseRaw.TryGetValue(normalized, out var baseEntry))
                    {
                        comparisons.Add((raw, baseEntry, normalized));
                    }
                }

                if (comparisons is { Count: > 0 } && layout.MainPak is { } mainPak)
                {
                    var modOutput = scratch.EnsureDirectory(
                        "mods/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var baseOutput = scratch.EnsureDirectory(
                        "bases/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    var modEntries = new List<DrgPakExtractEntry>(comparisons.Count);
                    var baseEntries = new List<DrgPakExtractEntry>(comparisons.Count);
                    foreach (var comparison in comparisons)
                    {
                        modEntries.Add(new DrgPakExtractEntry(
                            comparison.ModRaw, comparison.Normalized));
                        baseEntries.Add(new DrgPakExtractEntry(
                            comparison.BaseRaw, comparison.Normalized));
                    }
                    await DrgPak.ExtractInAsync(
                        codec, path, modEntries, modOutput, work, ct).ConfigureAwait(false);
                    await DrgPak.ExtractInAsync(
                        codec, mainPak, baseEntries, baseOutput, work, ct).ConfigureAwait(false);
                    foreach (var comparison in comparisons)
                    {
                        var modFile = Path.Combine(
                            modOutput,
                            comparison.Normalized.Replace('/', Path.DirectorySeparatorChar));
                        var baseFile = Path.Combine(
                            baseOutput,
                            comparison.Normalized.Replace('/', Path.DirectorySeparatorChar));
                        if (FilesEqual(modFile, baseFile))
                        {
                            modIssues++;
                            issues.Add(new DrgIssue(
                                "drg-unmodified-asset",
                                DrgIssueSeverity.Warning,
                                $"{mod.Name} ships an unmodified base-game asset.",
                                [mod.Name],
                                comparison.Normalized,
                                "Remove the asset from the mod; it only bloats the pak."));
                        }
                    }
                }

                foreach (var (stem, exts) in paired)
                {
                    if (exts.Count == 1)
                    {
                        splitPairs++;
                        modIssues++;
                        var missing = exts.Contains(".uasset")
                            ? ".uexp" : ".uasset";
                        issues.Add(new DrgIssue(
                            "drg-split-asset-pair",
                            DrgIssueSeverity.Warning,
                            $"{mod.Name} has '{stem}{exts.First()}' without its {missing} pair.",
                            [mod.Name],
                            stem,
                            "Re-cook the asset; UE4 needs both halves of the pair."));
                    }
                }

                if (files.Count == 0)
                {
                    modIssues++;
                    issues.Add(new DrgIssue(
                        "drg-empty-pak",
                        DrgIssueSeverity.Error,
                        $"{mod.Name} is an empty pak.",
                        [mod.Name],
                        path,
                        "Re-cook or re-download the mod."));
                }
                if (!int.TryParse(
                        listing.PakVersion.ToString().TrimStart('V'),
                        System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var version) || version < 11)
                {
                    modIssues++;
                    issues.Add(new DrgIssue(
                        "drg-outdated-pak",
                        DrgIssueSeverity.Warning,
                        $"{mod.Name} uses pak version {listing.PakVersion}; DRG ships V11.",
                        [mod.Name],
                        path,
                        "Re-cook the mod for the current engine."));
                }

                mods.Add(new DrgModAudit(
                    mod.Name,
                    mod.Enabled,
                    index,
                    new FileInfo(path).Length,
                    mod.Sha256,
                    listing.PakVersion,
                    files.Count,
                    assets,
                    shaders,
                    nonAssets,
                    splitPairs,
                    hasRegistry,
                    baseOverrides,
                    conflictCount,
                    modIssues));
            }
            catch (DrgPakException exception) when (DrgPak.IsCodecRefusal(exception.Code))
            {
                throw;
            }
            catch (Exception exception) when (exception is DrgPakException
                or IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                mods.Add(EmptyMod(mod, index));
                issues.Add(new DrgIssue(
                    "drg-pak-unreadable",
                    DrgIssueSeverity.Error,
                    $"{mod.Name}: {exception.Message}",
                    [mod.Name],
                    path,
                    "Re-add the mod; the pak cannot be read."));
            }
        }

        var conflicts = new List<DrgConflict>();
        foreach (var (path, owners) in claims.OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            if (owners.Count < 2)
                continue;
            var conflict = new DrgConflict(path, owners[0], owners.Skip(1).ToArray());
            conflicts.Add(conflict);
            issues.Add(new DrgIssue(
                "drg-path-conflict",
                DrgIssueSeverity.Warning,
                $"'{conflict.Winner}' wins '{path}' over {string.Join(", ", conflict.Losers)}.",
                conflict.Mods,
                path,
                "Reorder the profile (first wins) or remove the overlapping mod."));
        }
        if (conflicts.Count > 0)
        {
            mods = mods.Select(mod => mod with
            {
                Conflicts = conflicts.Count(conflict => conflict.Mods.Contains(mod.Name)),
                Issues = mod.Issues,
            }).ToList();
        }

        foreach (var group in document.Mods
            .GroupBy(mod => mod.Sha256, StringComparer.Ordinal)
            .Where(group => group.Count() > 1))
        {
            var names = group.Select(mod => mod.Name).ToArray();
            issues.Add(new DrgIssue(
                "drg-duplicate-content",
                DrgIssueSeverity.Info,
                $"The same pak is installed under {names.Length} names: {string.Join(", ", names)}.",
                names,
                Fix: "Keep one copy unless the duplicate names are intentional."));
        }

        var modIoById = document.Mods
            .Where(mod => mod.ModIoModId is not null)
            .GroupBy(mod => mod.ModIoModId!.Value)
            .ToDictionary(group => group.Key, group => group.First());
        foreach (var mod in document.Mods.Where(mod => mod.Enabled && mod.Dependencies.Count > 0))
        {
            var missing = mod.Dependencies
                .Where(id => !modIoById.ContainsKey(id))
                .ToArray();
            if (missing.Length > 0)
            {
                issues.Add(new DrgIssue(
                    "drg-modio-dependency-missing",
                    DrgIssueSeverity.Warning,
                    $"'{mod.Name}' needs mod.io mod(s) {string.Join(", ", missing)}, which "
                    + "are not in the profile.",
                    [mod.Name],
                    Fix: $"rl drg mods update \"{mod.Name}\" --allow-network --allow-write"));
            }
            var disabled = mod.Dependencies
                .Where(id => modIoById.TryGetValue(id, out var dependency)
                    && !dependency.Enabled)
                .Select(id => modIoById[id].Name)
                .ToArray();
            if (disabled.Length > 0)
            {
                issues.Add(new DrgIssue(
                    "drg-modio-dependency-disabled",
                    DrgIssueSeverity.Warning,
                    $"'{mod.Name}' needs {string.Join(", ", disabled)}, which are disabled.",
                    [mod.Name, .. disabled],
                    Fix: $"rl drg mods enable \"{mod.Name}\""));
            }
        }

        if (enabled.Length == 0)
        {
            issues.Add(new DrgIssue(
                "drg-no-enabled-mods",
                DrgIssueSeverity.Info,
                $"Profile '{document.Name}' has no enabled mods.",
                [],
                Fix: "Enable a mod or run: rl drg mods uninstall --yes"));
        }

        return new DrgAuditReport(document.Name, mods, conflicts, issues);
    }

    private static async Task<DrgPakListing?> TryListBaseAsync(
        DrgLayout layout,
        IDrgPakCodec codec,
        string work,
        CancellationToken ct)
    {
        try
        {
            if (layout.MainPak is not { } mainPak || !File.Exists(mainPak))
                return null;
            return await DrgPak.ListInAsync(codec, mainPak, work, ct).ConfigureAwait(false);
        }
        catch (DrgPakException exception) when (DrgPak.IsCodecRefusal(exception.Code))
        {
            throw;
        }
        catch (Exception exception) when (exception is DrgPakException
            or IOException
            or UnauthorizedAccessException
            or InvalidDataException)
        {
            return null;
        }
    }

    private static bool FilesEqual(string left, string right)
    {
        try
        {
            var leftInfo = new FileInfo(left);
            var rightInfo = new FileInfo(right);
            if (!leftInfo.Exists || !rightInfo.Exists || leftInfo.Length != rightInfo.Length)
                return false;
            using var leftStream = new FileStream(
                left, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.SequentialScan);
            using var rightStream = new FileStream(
                right, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.SequentialScan);
            Span<byte> leftBuffer = stackalloc byte[8192];
            Span<byte> rightBuffer = stackalloc byte[8192];
            while (true)
            {
                var leftRead = leftStream.Read(leftBuffer);
                var rightRead = rightStream.Read(rightBuffer);
                if (leftRead != rightRead)
                    return false;
                if (leftRead == 0)
                    return true;
                if (!leftBuffer[..leftRead].SequenceEqual(rightBuffer[..rightRead]))
                    return false;
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static string AuditCachePath(
        DrgLayout layout, DrgProfileDocument document, bool includeBase)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendAuditValue(hash, "drg-audit-v1");
        AppendAuditValue(hash, includeBase ? "base" : "profile");
        AppendAuditValue(hash, document.Name);
        foreach (var mod in document.Mods)
        {
            AppendAuditValue(hash, mod.Name);
            AppendAuditValue(hash, mod.Enabled ? "1" : "0");
            AppendAuditValue(hash, mod.Sha256);
            AppendAuditValue(hash, mod.Size.ToString(System.Globalization.CultureInfo.InvariantCulture));
            AppendAuditValue(hash, mod.PakVersion);
            AppendAuditValue(hash, mod.MountPoint);
            AppendAuditFile(hash, layout.LibraryFile(mod.Sha256));
        }
        if (includeBase)
            AppendAuditFile(hash, layout.MainPak);
        var fingerprint = Convert.ToHexStringLower(hash.GetHashAndReset());
        return Path.Combine(layout.LauncherRoot, ".audit", document.Name + "-" + fingerprint + ".json");
    }

    private static void AppendAuditFile(IncrementalHash hash, string? path)
    {
        if (path is null || !File.Exists(path))
        {
            AppendAuditValue(hash, "missing");
            return;
        }
        var info = new FileInfo(path);
        AppendAuditValue(hash, info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AppendAuditValue(hash, info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static void AppendAuditValue(IncrementalHash hash, string value)
    {
        hash.AppendData(Encoding.UTF8.GetBytes(value));
        hash.AppendData([0]);
    }

    private static bool TryReadAuditCache(
        string path, string profile, out DrgAuditReport? report)
    {
        report = null;
        try
        {
            if (!File.Exists(path))
                return false;
            var cached = AtomicFile.ReadJson<DrgAuditReport>(path, AuditCacheJson);
            if (cached is null
                || !string.Equals(cached.Profile, profile, StringComparison.Ordinal))
            {
                return false;
            }
            report = cached;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException)
        {
            TryDeleteAuditFile(path);
            return false;
        }
    }

    private static void WriteAuditCache(string path, DrgAuditReport report)
    {
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            AtomicFile.WriteJson(path, report, AuditCacheJson);
            var stale = Directory.EnumerateFiles(directory, report.Profile + "-*.json")
                .Select(file => new FileInfo(file))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Skip(4)
                .ToArray();
            foreach (var file in stale)
                TryDeleteAuditFile(file.FullName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A cache miss only costs the next audit, never the command.
        }
    }

    private static void TryDeleteAuditFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static DrgModAudit EmptyMod(DrgProfileMod mod, int order) =>
        new(mod.Name, mod.Enabled, order, mod.Size, mod.Sha256, mod.PakVersion, 0, 0, 0, 0, 0,
            false, 0, 0, 1);
}
