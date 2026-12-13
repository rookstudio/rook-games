using System.Text.RegularExpressions;
using Re.Eco.Terraria;
using Re.GameKit;
using Re.Product;
using Re.Steam;

namespace Re.Module.Terraria;

/// <summary>Terraria's read-only diagnostics over the four files tModLoader writes to
/// <c>tModLoader-Logs</c> in the install directory: <c>client.log</c>, <c>server.log</c>,
/// <c>Natives.log</c> and <c>Launch.log</c>. The launch scripts create the last two before the
/// managed runtime starts, so they are the only evidence for a bootstrap failure. It never writes,
/// launches or reaches the network.</summary>
internal sealed class TerrariaDiagnosticGame : IDiagnostics
{
    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;
    private const int MaximumTailBytes = 256 * 1024;

    private static readonly (string Id, string File, string Kind, string Display)[] LogNames =
    [
        ("client-log", "client.log", DiagnosticSourceKinds.SessionLog, "tModLoader client log"),
        ("server-log", "server.log", DiagnosticSourceKinds.SessionLog, "tModLoader server log"),
        ("natives-log", "Natives.log", DiagnosticSourceKinds.GameLog, "Natives.log"),
        ("launch-log", "Launch.log", DiagnosticSourceKinds.GameLog, "Launch.log"),
    ];

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            "terraria.jit-exception",
            DiagnosticSeverities.Error,
            "A mod failed JIT loading",
            "tModLoader could not compile a mod's types at load time, usually because a "
                + "weakly-referenced mod is absent. The evidence names the failing type.",
            @"Terraria\.ModLoader\.Exceptions\.JITException|\bJITException\b",
            0.95,
            "rl terraria mods list"),
        new(
            "terraria.missing-dependency",
            DiagnosticSeverities.Error,
            "A required mod is missing",
            "tModLoader reported 'Missing mod: ... required by ...'. Install the dependency or "
                + "disable the dependent mod.",
            @"Missing mod: \S+ required by \S+",
            0.9,
            "rl terraria mods list"),
        new(
            "terraria.hash-mismatch",
            DiagnosticSeverities.Error,
            "A mod archive failed its hash check",
            "tModLoader refused a .tmod whose hash does not match its contents; a partial "
                + "download or a modified file is corrupt.",
            @"LoadErrorHashMismatchCorrupted|Hash mismatch, data blob",
            0.95,
            "rl terraria mods update --allow-sources --allow-launch"),
        new(
            "terraria.dotnet-bootstrap",
            DiagnosticSeverities.Error,
            "The private .NET runtime did not install",
            "The tModLoader launch script could not download its private dotnet runtime, or the "
                + "previous launch failed before writing a client log.",
            @"Download of portable dotnet runtime seems to have failed|"
                + @"Last Run Attempt Failed to Start tModLoader",
            0.9,
            "rl terraria play --edition tmodloader --allow-launch"),
    ];

    /// <summary>Credential-shaped values tModLoader can echo from launch arguments or a server
    /// config. The excerpt never leaves the launcher with the value.</summary>
    private static readonly Regex SensitiveValue = new(
        @"(?i)(?<key>\b(?:password|pass|token|sessiontoken|accesstoken|authorization|auth)\b)"
            + @"(\s*[:=]\s*|\s+)(?<value>[^\s,;""]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SteamId64 = new(
        @"\b7656\d{13}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly SteamEnvironment? _environment;

    public TerrariaDiagnosticGame(SteamEnvironment? environment)
    {
        _environment = environment;
    }

    /// <inheritdoc />
    public string GameId => TerrariaGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        EnsureInstance(instanceId);
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(DescribeSources());
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureInstance(request.InstanceId);
        var declared = DescribeSources();
        var selected = string.IsNullOrWhiteSpace(request.SourceId)
            ? declared
            : declared.Where(source => string.Equals(
                    source.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        if (!string.IsNullOrWhiteSpace(request.SourceId) && selected.Count == 0)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Terraria declares no diagnostic source '{request.SourceId}' for instance "
                + $"'{request.InstanceId}'.");
        }

        var findings = new List<DiagnosticFinding>();
        var warnings = new List<string>();
        if (declared.Count == 0)
        {
            warnings.Add(NoLogsDetail());
        }

        foreach (var source in selected)
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try
            {
                text = await ReadTailAsync(source.Path, request.TailLines, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
                continue;
            }

            findings.AddRange(Analyze(source, text));
        }

        if (findings.Count > 0)
        {
            warnings.Add(
                "Log rules match tModLoader's English messages; a non-English client log may "
                + "contain the same failure with different wording.");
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

    private static void EnsureInstance(string instanceId)
    {
        if (!string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"Terraria has no instance '{instanceId}'; its one install is "
                + $"'{ContentInstanceIds.Single}'.");
        }
    }

    private string NoLogsDetail()
    {
        var install = InstallDirectory();
        return string.IsNullOrWhiteSpace(install)
            ? "No tModLoader installation was found, so no tModLoader-Logs files are available."
            : $"No client.log, server.log, Natives.log or Launch.log was found under "
                + $"'{Path.Combine(install, "tModLoader-Logs")}'.";
    }

    private string? InstallDirectory() =>
        _environment?.FindApp(TerrariaSteam.TModLoaderAppId)?.InstallDirectory;

    private IReadOnlyList<DiagnosticSource> DescribeSources()
    {
        var install = InstallDirectory();
        if (string.IsNullOrWhiteSpace(install))
            return [];
        var logs = Path.Combine(install, "tModLoader-Logs");
        if (!Directory.Exists(logs))
            return [];
        var sources = new List<DiagnosticSource>(LogNames.Length);
        foreach (var (id, file, kind, display) in LogNames)
        {
            var path = Path.Combine(logs, file);
            if (File.Exists(path))
                sources.Add(new DiagnosticSource(id, kind, Path.GetFullPath(path), display));
        }
        return sources;
    }

    private static async Task<string> ReadTailAsync(
        string path,
        int tailLines,
        CancellationToken ct)
    {
        try
        {
            var tail = await LogTailReader.ReadAsync(
                path,
                new LogTailOptions
                {
                    Lines = Math.Clamp(tailLines, 1, 2000),
                    MaxBytes = MaximumTailBytes,
                    MaxLineCharacters = 64 * 1024,
                },
                ct).ConfigureAwait(false);
            return string.Join('\n', tail.Records.Select(record => record.Text));
        }
        catch (LogTailException)
        {
            // A vanished or linked source is not evidence; the other sources stay useful.
            return string.Empty;
        }
    }

    private static IEnumerable<DiagnosticFinding> Analyze(DiagnosticSource source, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        var lines = text.Split('\n');
        foreach (var rule in Rules)
        {
            var evidence = new List<DiagnosticEvidence>();
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (!rule.Pattern.IsMatch(line))
                    continue;
                if (evidence.Count < MaximumEvidencePerFinding)
                {
                    evidence.Add(new DiagnosticEvidence(
                        source.Id,
                        index + 1,
                        Redact(line.Trim(), MaximumExcerptCharacters)));
                }
            }

            if (evidence.Count == 0)
                continue;

            yield return new DiagnosticFinding(
                rule.Code,
                rule.Severity,
                rule.Title,
                rule.Detail,
                rule.Next,
                rule.Confidence)
            {
                Evidence = evidence,
            };
        }
    }

    private static string Redact(string value, int limit)
    {
        var redacted = SensitiveValue.Replace(value, "${key}=[redacted]");
        redacted = SteamId64.Replace(redacted, "<steamid>");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
            redacted = redacted.Replace(home, "~", StringComparison.Ordinal);
        return redacted.Length <= limit ? redacted : redacted[..limit] + "...";
    }

    private sealed record DiagnosticRule(
        string Code,
        string Severity,
        string Title,
        string Detail,
        string PatternText,
        double Confidence,
        string? Next)
    {
        public Regex Pattern { get; } = new(
            PatternText,
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }
}
