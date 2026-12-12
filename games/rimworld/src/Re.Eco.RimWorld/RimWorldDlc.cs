using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>One official expansion as Steam and the install directory each describe it. A GOG or
/// direct install has no Steam app id; a Steam install can record a DLC depot while its
/// <c>Data</c> folder is missing, which is the mismatch this record makes visible.</summary>
public sealed record RimWorldDlcContent(
    uint? SteamAppId,
    string Name,
    bool SteamRecorded,
    bool ContentPresent,
    string? Directory);

/// <summary>The DLC folders and Steam app ids found for one install, plus the mismatches between
/// them. These are local manifest and directory facts, not an entitlement check.</summary>
public sealed record RimWorldDlcState(
    IReadOnlyList<RimWorldDlcContent> Content,
    IReadOnlyList<RimWorldDiagnostic> Issues)
{
    /// <summary>An install with no readable content directory or Steam manifest.</summary>
    public static RimWorldDlcState Empty { get; } = new([], []);
}

/// <summary>Reconciles RimWorld's <c>Data/&lt;Dlc&gt;</c> folders with the DLC app ids Steam writes
/// into app 294100's <c>InstalledDepots</c> records. The known mapping only names shipping
/// expansions; an unknown Steam DLC id is reported rather than guessed.</summary>
public static class RimWorldDlc
{
    /// <summary>The DLC app ids Steam uses for the shipping expansions, in canonical load order.</summary>
    public static readonly IReadOnlyList<(uint AppId, string Folder)> KnownApps =
    [
        (1149640, "Royalty"),
        (1392840, "Ideology"),
        (1826140, "Biotech"),
        (2380740, "Anomaly"),
        (3022790, "Odyssey"),
    ];

    /// <summary>Reads the content folders and Steam app manifest without writing anything.</summary>
    public static RimWorldDlcState Inspect(string? contentDir, SteamEnvironment? steam)
    {
        if (string.IsNullOrWhiteSpace(contentDir))
            return RimWorldDlcState.Empty;

        var folders = ReadOfficialFolders(contentDir);
        var app = steam?.FindApp(RimWorldDiscovery.SteamAppId);
        var recorded = new HashSet<uint>(app?.DlcAppIds ?? Array.Empty<uint>());
        var hasSteamDlc = recorded.Count > 0;
        var entries = new List<RimWorldDlcContent>();
        var issues = new List<RimWorldDiagnostic>();
        var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (appId, folder) in KnownApps)
        {
            folders.TryGetValue(folder, out var directory);
            var installed = directory is not null;
            var steamRecorded = recorded.Contains(appId);
            if (!installed && !steamRecorded)
                continue;

            handled.Add(folder);
            entries.Add(new RimWorldDlcContent(
                appId, folder, steamRecorded, installed, directory));
            if (steamRecorded && !installed)
            {
                issues.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.DlcContentMissing,
                    $"Steam records RimWorld DLC '{folder}' (app {appId}) but "
                    + $"Data/{folder} is missing.",
                    paths: [Path.Combine(contentDir, "Data", folder)]));
            }
            else if (installed && hasSteamDlc && !steamRecorded)
            {
                issues.Add(RimWorldDiagnostic.Warning(
                    RimWorldDiagnosticCodes.DlcManifestMismatch,
                    $"Data/{folder} is installed but Steam's manifest records other DLC without "
                    + $"app {appId}. Check the local files or the Steam manifest.",
                    paths: [directory!]));
            }
        }

        var known = KnownApps.Select(item => item.AppId).ToHashSet();
        foreach (var appId in recorded.Where(id => !known.Contains(id)).Order())
        {
            entries.Add(new RimWorldDlcContent(appId, $"DLC {appId}", true, false, null));
            issues.Add(RimWorldDiagnostic.Info(
                RimWorldDiagnosticCodes.DlcUnknownApp,
                $"Steam records DLC app {appId} with no known RimWorld content folder."));
        }

        foreach (var (folder, directory) in folders
            .Where(item => !handled.Contains(item.Key))
            .OrderBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
        {
            entries.Add(new RimWorldDlcContent(null, folder, false, true, directory));
        }

        return new RimWorldDlcState(entries, issues);
    }

    private static IReadOnlyDictionary<string, string> ReadOfficialFolders(string contentDir)
    {
        var data = Path.Combine(contentDir, "Data");
        if (!Directory.Exists(data))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var directory in Directory.GetDirectories(data)
                .Where(directory => File.Exists(Path.Combine(
                    directory, RimWorldAboutReader.AboutRelativePath)))
                .Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(directory);
                if (!name.Equals("Core", StringComparison.OrdinalIgnoreCase))
                    folders[name] = directory;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return folders;
        }
        return folders;
    }
}
