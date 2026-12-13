using System.Text.RegularExpressions;
using Re.Eco.Sunrise;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's diagnostic surface: the current run's <c>logs/latest.log</c> and the newest
/// <c>crash-reports/crash-*-client.txt</c>. The rules name the failures a player can act on:
/// missing or stale prepared files, the preparation JDK, a native-mod or mod dependency refusal,
/// a rejected session, and the crash report itself. Reads are tail-bounded and redacted; nothing
/// is written, launched or fetched.</summary>
internal sealed class SunriseDiagnosticGame(SunriseState state) : IDiagnostics
{
    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;
    private const int MaximumTailBytes = 256 * 1024;

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            "sunrise.crash.report",
            DiagnosticSeverities.Error,
            "Sunrise crashed",
            "The newest crash report records the failure and the last log lines before it.",
            @"^Description: .+",
            0.99,
            null),
        new(
            "sunrise.resources",
            DiagnosticSeverities.Error,
            "Prepared game files are missing or damaged",
            "Sunrise could not use the prepared Mojang files; prepare the selected build again.",
            @"Sunrise's prepared game files|contains server-only game files",
            0.95,
            "rl sunrise prepare --allow-network --allow-write"),
        new(
            "sunrise.java",
            DiagnosticSeverities.Error,
            "Java preparation runtime is missing",
            "sunrise-prepare needs a Java runtime at the build's pinned major version.",
            @"\bJava \d+ is needed\b|\bis Java \d+; Java \d+ or newer is needed\b",
            0.95,
            "rl sunrise prepare --allow-network --allow-write"),
        new(
            "sunrise.native-mod",
            DiagnosticSeverities.Error,
            "A native mod failed",
            "Sunrise attributed the failure to native mod code; rebuild or disable that mod.",
            @"\bin native mod [a-z0-9_]+|\bnative mod\b.*\b(?:failed|refused|panic|could not)\b",
            0.9,
            "rl content list --game eco:sunrise"),
        new(
            "sunrise.mod",
            DiagnosticSeverities.Error,
            "A mod dependency cannot load",
            "An installed mod is missing a required mod, has the wrong version, or is incompatible.",
            @"\brequires missing mod\b|\brequires [a-z0-9_]+ [^,]*but installed version is\b|"
                + @"\bis incompatible with [a-z0-9_]+ ",
            0.9,
            "rl content list --game eco:sunrise"),
        new(
            "sunrise.session",
            DiagnosticSeverities.Error,
            "The online session was rejected",
            "Sunrise or a server rejected the session; sign in again or play offline.",
            @"\bInvalid session\b|\bFailed to verify username\b|"
                + @"\bsession service\b.*\b(?:reject|refus|invalid|expired|failed)\b",
            0.85,
            "rl sunrise accounts"),
    ];

    private static readonly Regex SensitiveValue = new(
        @"(?i)\b(access[-_]?token|refresh[-_]?token|session[-_]?token|authorization|bearer|"
            + @"sunrise[-_]?session[-_]?file)\b\s*[:=]\s*[^\s,;""]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public string GameId => SunriseGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return DescribeSources(instance);
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        var declared = DescribeSources(instance);
        var selected = string.IsNullOrWhiteSpace(request.SourceId)
            ? declared
            : declared.Where(source => string.Equals(
                    source.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        if (!string.IsNullOrWhiteSpace(request.SourceId) && selected.Count == 0)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Sunrise declares no diagnostic source '{request.SourceId}' for instance "
                + $"'{request.InstanceId}'.");
        }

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
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
                continue;
            }

            findings.AddRange(Analyze(source, text, instance.Id));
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

    private async Task<SunriseLocalInstance> ResolveAsync(
        string instanceId,
        CancellationToken ct)
    {
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        if (SunriseTargets.TryFind(instances, instanceId, out var instance))
            return instance;
        throw new DiagnosticException(
            DiagnosticErrorCodes.NoInstance,
            $"Sunrise instance '{instanceId}' does not exist.");
    }

    private static IReadOnlyList<DiagnosticSource> DescribeSources(SunriseLocalInstance instance)
    {
        var sources = new List<DiagnosticSource>(2);
        var log = Path.Combine(instance.Home, "logs", "latest.log");
        if (File.Exists(log))
        {
            sources.Add(new DiagnosticSource(
                "latest-log",
                DiagnosticSourceKinds.SessionLog,
                Path.GetFullPath(log),
                "latest.log"));
        }

        if (NewestCrashReport(Path.Combine(instance.Home, "crash-reports")) is { } crash)
        {
            sources.Add(new DiagnosticSource(
                "crash-report",
                DiagnosticSourceKinds.CrashReport,
                Path.GetFullPath(crash),
                "Newest crash report"));
        }

        return sources;
    }

    private static string? NewestCrashReport(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
                return null;
            return Directory.EnumerateFiles(directory, "crash-*-client.txt")
                .Select(path => (Path: path, Modified: LastWrite(path)))
                .OrderByDescending(item => item.Modified)
                .ThenByDescending(item => item.Path, StringComparer.Ordinal)
                .Select(item => item.Path)
                .FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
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
            // A linked or vanished source is not evidence; the diagnostic run stays useful.
            return string.Empty;
        }
    }

    private static IEnumerable<DiagnosticFinding> Analyze(
        DiagnosticSource source,
        string text,
        string instanceId)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;

        var lines = text.Split('\n');
        foreach (var rule in Rules)
        {
            var evidence = new List<DiagnosticEvidence>();
            var matches = 0;
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (!rule.Pattern.IsMatch(line))
                    continue;
                matches++;
                if (evidence.Count < MaximumEvidencePerFinding)
                {
                    evidence.Add(new DiagnosticEvidence(
                        source.Id,
                        index + 1,
                        Redact(line.Trim(), MaximumExcerptCharacters)));
                }
            }

            if (matches == 0)
                continue;

            yield return new DiagnosticFinding(
                rule.Code,
                rule.Severity,
                rule.Title,
                rule.Detail,
                rule.NextFor(instanceId),
                rule.Confidence)
            {
                Evidence = evidence,
            };
        }
    }

    private static string Redact(string value, int limit)
    {
        var redacted = SensitiveValue.Replace(value, "$1=[redacted]");
        return redacted.Length <= limit
            ? redacted
            : redacted[..limit] + "...";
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
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Multiline);

        public string? NextFor(string instanceId) =>
            Next is null
                ? null
                : Code is "sunrise.mod" or "sunrise.native-mod"
                    ? $"{Next} --instance {instanceId}"
                    : Next;
    }
}
