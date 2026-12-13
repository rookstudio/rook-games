using System.Text.RegularExpressions;
using Re.Eco.RimWorld;
using Re.GameKit;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's diagnostic capability over the Unity/Waylith <c>Player.log</c>. It declares
/// only the log files that exist, tails them with a byte and line cap, redacts user paths and
/// credential-shaped values, and recognizes the failure text RimWorld, RimSort and the modding
/// community document: a mod exception with its namespace, a rejected dependency, a duplicate
/// package id, an unsupported version, an XML load failure, an out-of-memory fault and a graphics
/// initialization failure. It never writes, launches or reaches the network.</summary>
internal sealed class RimWorldDiagnostics(RimWorldWorkspace workspace) : IDiagnostics
{
    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;
    private const int MaximumTailBytes = 256 * 1024;
    private const int MaximumTailLines = 2_000;
    private const int MaximumStackLookahead = 24;

    private static readonly Regex ModExceptionLine = new(
        @"^(?:\[[^\]]+\]\s*)?Exception (?:in|filling window for|filling tab|doing inspect pane)\b"
            + @"[^:]*:\s*System\.[A-Za-z0-9_.]+Exception",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExceptionContext = new(
        @"^(?:\[[^\]]+\]\s*)?Exception (?:in|filling window for|filling tab|doing inspect pane)"
            + @"\s+(?<context>[^:]+):",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex StackFrame = new(
        @"^\s+at\s+(?<method>[A-Za-z_][A-Za-z0-9_.`+<>|$-]*)\s",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex MissingDependency = new(
        @"^Mod (?<name>.+?) dependency \((?<id>[^)]+)\) needs to have <downloadUrl> and/or "
            + @"<steamWorkshopUrl> specified\."
            + @"|^Mod (?<name>.+?) has a dependency with invalid <packageId>: (?<id>\S+)"
            + @"|(?:\[[^\]]+\]\s*)?Failed to load mod '(?<name>.+?)', .+? "
            + @"\(version .+? or later\) is required!",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DuplicatePackageId = new(
        @"Tried loading mod with the same packageId multiple times: (?<id>[A-Za-z0-9_.]+?)\. "
            + @"Ignoring the duplicates\.",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UnsupportedVersion = new(
        @"^Mod (?<name>.+?) is missing supported versions list in About\.xml!"
            + @"|^Mod (?<name>.+?): targetVersion field is obsolete, use supportedVersions instead\.",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex InvalidMetadata = new(
        @"^Mod (?<name>.+?) is missing packageId in About\.xml!"
            + @"|^Mod (?<name>.+?) <packageId> \((?<id>.+?)\) is not in valid format\.",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex XmlLoadFailure = new(
        @"^Exception loading file at .+?\. Loading defaults instead\."
            + @"|^XML error: .+"
            + @"|^Could not resolve cross-reference(?: to)? .+"
            + @"|^Exception loading list element .+ from XML"
            + @"|^Could not find type named .+ from node .+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex OutOfMemory = new(
        @"\bOutOfMemoryException: Out of memory\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex GraphicsInitialization = new(
        @"InitializeEngineGraphics failed|Failed to initialize graphics",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex UserDirectory = new(
        @"(?<prefix>[A-Z]:\\Users\\)[^\\\s]+|(?<prefix>/(?:home|Users)/)[^/\s]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SteamId = new(
        @"\b7656119\d{10}\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> CoreNamespaces = new(StringComparer.Ordinal)
    {
        "System", "Verse", "RimWorld", "UnityEngine", "Unity", "Mono", "HarmonyLib",
        "HarmonyMod", "Steamworks", "D3D11", "Microsoft", "Newtonsoft", "JetBrains", "Ionic",
    };

    /// <inheritdoc />
    public string GameId => RimWorldGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var install = Resolve(instanceId);
        return Task.FromResult(DescribeSources(install));
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var install = Resolve(request.InstanceId);
        var declared = DescribeSources(install);
        var selected = string.IsNullOrWhiteSpace(request.SourceId)
            ? declared
            : declared.Where(source => string.Equals(
                    source.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        if (!string.IsNullOrWhiteSpace(request.SourceId) && selected.Count == 0)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"RimWorld declares no diagnostic source '{request.SourceId}' for instance "
                + $"'{request.InstanceId}'.");
        }

        var mods = InstalledMods();
        var findings = new List<DiagnosticFinding>();
        var warnings = new List<string>();
        foreach (var source in selected)
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try
            {
                text = await ReadTailAsync(source.Path, request.TailLines, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or LogTailException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
                continue;
            }

            findings.AddRange(Analyze(source, text, mods));
        }

        return new DiagnosticReport(
            GameId,
            request.InstanceId,
            DateTimeOffset.UtcNow.ToString("O"),
            findings,
            warnings)
        {
            Sources = declared,
        };
    }

    private RimWorldInstall Resolve(string instanceId)
    {
        if (!string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"RimWorld exposes one install as '{ContentInstanceIds.Single}', not "
                + $"'{instanceId}'.");
        }
        var install = workspace.ResolveInstall();
        if (!install.Found)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                "RimWorld is not installed, so there is no session log to diagnose. Run "
                + "'rl rimworld setup --game-dir <path>' first.");
        }
        return install;
    }

    private IReadOnlyList<DiagnosticSource> DescribeSources(RimWorldInstall install)
    {
        var sources = new List<DiagnosticSource>(2);
        Add("log", DiagnosticSourceKinds.SessionLog, "Player.log", previous: false);
        Add("previous-log", DiagnosticSourceKinds.GameLog, "Player-prev.log", previous: true);
        return sources;

        void Add(string id, string kind, string display, bool previous)
        {
            var path = workspace.LogCandidates(install, previous)
                .Where(File.Exists)
                .OrderByDescending(LastWrite)
                .FirstOrDefault();
            if (path is not null)
                sources.Add(new DiagnosticSource(id, kind, path, display));
        }
    }

    private static DateTime LastWrite(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static async Task<string> ReadTailAsync(
        string path,
        int tailLines,
        CancellationToken ct)
    {
        var tail = await LogTailReader.ReadAsync(
            path,
            new LogTailOptions
            {
                Lines = Math.Clamp(tailLines, 1, MaximumTailLines),
                MaxBytes = MaximumTailBytes,
                MaxLineCharacters = 8 * 1024,
            },
            ct).ConfigureAwait(false);
        return string.Join('\n', tail.Records.Select(record => record.Text));
    }

    private IReadOnlyList<RimWorldMod> InstalledMods()
    {
        try
        {
            return workspace.ListMods(includeInactive: true).Mods;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return [];
        }
    }

    private static IEnumerable<DiagnosticFinding> Analyze(
        DiagnosticSource source,
        string text,
        IReadOnlyList<RimWorldMod> mods)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var findings = new List<DiagnosticFinding>();

        AddLoadExceptions(source, lines, mods, findings);
        AddMatches(
            source,
            lines,
            MissingDependency,
            match => match.Groups["id"].Success
                ? match.Groups["id"].Value
                : match.Groups["name"].Value,
            "rimworld.mod.missing-dependency",
            DiagnosticSeverities.Error,
            "Mod dependency was rejected",
            "A dependency is missing its install source or an invalid package id, or a required "
                + "library version was not found.",
            "rl rimworld mods deps",
            0.9,
            findings);
        AddMatches(
            source,
            lines,
            DuplicatePackageId,
            match => match.Groups["id"].Value,
            "rimworld.mod.duplicate-package-id",
            DiagnosticSeverities.Error,
            "Duplicate package id",
            "The game loaded two mods with the same package id and ignored the duplicates.",
            "rl rimworld mods validate",
            0.95,
            findings);
        AddMatches(
            source,
            lines,
            UnsupportedVersion,
            match => match.Groups["name"].Value,
            "rimworld.mod.unsupported-version",
            DiagnosticSeverities.Warning,
            "Mod version metadata is missing or obsolete",
            "A mod has no supportedVersions entry or still uses the obsolete targetVersion field.",
            "rl rimworld mods validate",
            0.85,
            findings);
        AddMatches(
            source,
            lines,
            InvalidMetadata,
            match => match.Groups["id"].Success
                ? match.Groups["id"].Value
                : match.Groups["name"].Value,
            "rimworld.mod.invalid-metadata",
            DiagnosticSeverities.Warning,
            "About.xml metadata is invalid",
            "A mod is missing a packageId or declared one in a format RimWorld rejects.",
            "rl rimworld mods validate",
            0.85,
            findings);
        AddMatches(
            source,
            lines,
            XmlLoadFailure,
            match => match.Value,
            "rimworld.xml.load-failure",
            DiagnosticSeverities.Error,
            "XML content failed to load",
            "RimWorld logged an XML error, a missing cross-reference or a missing type. Fix the "
                + "first XML error because later errors cascade.",
            "rl rimworld mods validate",
            0.9,
            findings);
        AddMatches(
            source,
            lines,
            OutOfMemory,
            match => match.Value,
            "rimworld.memory.out-of-memory",
            DiagnosticSeverities.Error,
            "Out of memory",
            "The game recorded an OutOfMemoryException; reduce the active mod set or free memory "
                + "before launching again.",
            null,
            0.95,
            findings);
        AddMatches(
            source,
            lines,
            GraphicsInitialization,
            match => match.Value,
            "rimworld.gpu.initialize-failed",
            DiagnosticSeverities.Error,
            "Graphics device could not initialize",
            "The game reported that it could not initialize its graphics device. Update the GPU "
                + "driver, check 3D acceleration, or try the integrated GPU.",
            null,
            0.9,
            findings);

        foreach (var finding in findings)
            yield return finding;
    }

    private static void AddLoadExceptions(
        DiagnosticSource source,
        string[] lines,
        IReadOnlyList<RimWorldMod> mods,
        List<DiagnosticFinding> findings)
    {
        var attributed = new Dictionary<string, List<DiagnosticEvidence>>(
            StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!ModExceptionLine.IsMatch(lines[index]))
                continue;
            var attribution = AttributeMod(lines, index, mods);
            if (attribution is null)
                continue;
            counts[attribution] = counts.TryGetValue(attribution, out var count) ? count + 1 : 1;
            if (!attributed.TryGetValue(attribution, out var evidence))
                attributed[attribution] = evidence = new List<DiagnosticEvidence>(
                    MaximumEvidencePerFinding);
            if (evidence.Count < MaximumEvidencePerFinding)
                evidence.Add(new DiagnosticEvidence(source.Id, index + 1, Excerpt(lines[index])));
        }

        if (attributed.Count == 0)
            return;
        var names = attributed.Keys
            .OrderByDescending(name => counts[name])
            .ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var total = counts.Values.Sum();
        findings.Add(new DiagnosticFinding(
            "rimworld.mod.load-exception",
            DiagnosticSeverities.Error,
            $"Mod exception: {names[0]}",
            $"{total} exception line(s) name {string.Join(", ", names.Take(5))}"
            + (names.Length > 5 ? " and more" : string.Empty)
            + ". The first frames are shown; the surrounding stack names the mod.",
            "rl rimworld mods list --all",
            0.8)
        {
            Evidence = attributed.Values
                .SelectMany(evidence => evidence)
                .Take(MaximumEvidencePerFinding)
                .ToArray(),
        });
    }

    /// <summary>Names the mod behind one exception line. A context type or stack frame outside
    /// RimWorld, Verse, Unity and the BCL is a mod namespace; a path under a mod's directory names
    /// the installed package id directly.</summary>
    private static string? AttributeMod(
        string[] lines,
        int index,
        IReadOnlyList<RimWorldMod> mods)
    {
        var line = lines[index];
        var context = ExceptionContext.Match(line);
        if (context.Success)
        {
            var segment = FirstSegment(context.Groups["context"].Value);
            if (segment is not null && !CoreNamespaces.Contains(segment))
                return segment;
        }

        var normalized = line.Replace('\\', '/');
        foreach (var mod in mods)
        {
            var path = mod.Path.Replace('\\', '/');
            var directory = Path.GetFileName(path);
            if (normalized.Contains(path, StringComparison.OrdinalIgnoreCase)
                || normalized.Contains($"/Mods/{directory}/", StringComparison.OrdinalIgnoreCase))
            {
                return mod.PackageId;
            }
        }

        for (var look = index + 1;
            look < Math.Min(lines.Length, index + MaximumStackLookahead);
            look++)
        {
            var frame = StackFrame.Match(lines[look]);
            if (!frame.Success)
                continue;
            var segment = FirstSegment(frame.Groups["method"].Value);
            if (segment is not null && !CoreNamespaces.Contains(segment))
                return segment;
        }
        return null;
    }

    private static string? FirstSegment(string value)
    {
        var trimmed = value.Trim();
        var dot = trimmed.IndexOf('.');
        if (dot <= 0)
            return null;
        var segment = trimmed[..dot];
        return segment.Length == 0 ? null : segment;
    }

    private static void AddMatches(
        DiagnosticSource source,
        string[] lines,
        Regex pattern,
        Func<Match, string> keyOf,
        string code,
        string severity,
        string title,
        string cause,
        string? next,
        double confidence,
        List<DiagnosticFinding> findings)
    {
        var keys = new List<string>();
        var evidence = new List<DiagnosticEvidence>(MaximumEvidencePerFinding);
        var count = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var match = pattern.Match(lines[index]);
            if (!match.Success)
                continue;
            count++;
            var key = keyOf(match).Trim();
            if (key.Length > 80)
                key = key[..80] + "…";
            if (key.Length > 0 && !keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                keys.Add(key);
            if (evidence.Count < MaximumEvidencePerFinding)
                evidence.Add(new DiagnosticEvidence(source.Id, index + 1, Excerpt(lines[index])));
        }
        if (count == 0)
            return;

        var named = keys.Count == 0
            ? string.Empty
            : " Observed: " + string.Join(", ", keys.Take(8))
                + (keys.Count > 8 ? " and more" : string.Empty) + ".";
        findings.Add(new DiagnosticFinding(
            code,
            severity,
            title,
            $"{cause} ({count} line(s)).{named}",
            next,
            confidence)
        {
            Evidence = evidence,
        });
    }

    private static string Excerpt(string line)
    {
        var value = LogRedactor.Redact(line.Trim());
        value = UserDirectory.Replace(value, match =>
            match.Groups["prefix"].Success
                ? match.Groups["prefix"].Value + "<user>"
                : "<user>");
        value = SteamId.Replace(value, "<steamid>");
        value = value.ReplaceLineEndings(" ");
        return value.Length <= MaximumExcerptCharacters
            ? value
            : value[..MaximumExcerptCharacters] + "…";
    }
}
