using System.Text.RegularExpressions;
using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>SS14's read-only diagnostic capability. It declares the newest engine session log,
/// the launcher failure journal and the content database, reads bounded tails, and recognizes the
/// five failures a person can act on: a native loader failure, a missing auth token, an
/// engine/module download failure, a server connection failure and a content integrity failure.
/// It never writes, launches or reaches the network.</summary>
internal sealed partial class SS14DiagnosticGame(SS14Game game) : IDiagnostics
{
    /// <summary>The one instance id SS14 exposes: the module-wide cache, not a per-server install.</summary>
    internal const string InstanceId = ContentInstanceIds.Single;

    /// <summary>Stable finding codes. A surface groups and links these; the prose may improve.</summary>
    internal const string NativeLoaderFailed = "ss14.native.load-failed";
    internal const string AuthTokenMissing = "ss14.auth.missing";
    internal const string DownloadFailed = "ss14.download.failed";
    internal const string ServerConnectionFailed = "ss14.server.unreachable";
    internal const string ContentIntegrityFailed = "ss14.content.integrity";

    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;
    private const int MaximumTailBytes = 256 * 1024;

    /// <inheritdoc />
    public string GameId => SS14GameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        EnsureInstance(instanceId);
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
                $"SS14 declares no diagnostic source '{request.SourceId}' for instance "
                + $"'{request.InstanceId}'.");
        }

        var findings = new List<DiagnosticFinding>();
        var warnings = new List<string>();
        var next = await NextPlayCommandAsync(ct).ConfigureAwait(false);
        foreach (var source in selected)
        {
            ct.ThrowIfCancellationRequested();
            if (!string.Equals(source.Id, "content-db", StringComparison.Ordinal))
            {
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

                findings.AddRange(Analyze(source, text, next));
                continue;
            }

            try
            {
                findings.AddRange(
                    await AnalyzeContentAsync(source, next, ct).ConfigureAwait(false));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
            }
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
        if (!string.Equals(instanceId, InstanceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"SS14 exposes one instance, '{InstanceId}', not '{instanceId}'.");
        }
    }

    private IReadOnlyList<DiagnosticSource> DescribeSources()
    {
        var sources = new List<DiagnosticSource>(3);
        var logs = game.LogFiles();
        if (logs.FirstOrDefault() is { } session)
        {
            sources.Add(new DiagnosticSource(
                "session-log",
                DiagnosticSourceKinds.SessionLog,
                session,
                System.IO.Path.GetFileName(session)));
        }

        var launcher = System.IO.Path.Combine(game.Root, "logs", SS14LauncherJournal.FileName);
        if (File.Exists(launcher))
        {
            sources.Add(new DiagnosticSource(
                "launcher-log",
                DiagnosticSourceKinds.GameLog,
                launcher,
                "Launcher failure journal"));
        }

        if (File.Exists(game.Content.DatabasePath))
        {
            sources.Add(new DiagnosticSource(
                "content-db",
                DiagnosticSourceKinds.Config,
                game.Content.DatabasePath,
                "Content database"));
        }
        return sources;
    }

    private async Task<string?> NextPlayCommandAsync(CancellationToken ct)
    {
        try
        {
            var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(document.LastServerAddress)
                ? null
                : $"rl ss14 play {document.LastServerAddress} --allow-download --allow-launch";
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<string> ReadTailAsync(
        string path,
        int tailLines,
        CancellationToken ct)
    {
        var lines = Math.Clamp(tailLines, 1, 2000);
        var info = new FileInfo(path);
        var start = Math.Max(0, info.Length - MaximumTailBytes);
        var records = new List<string>();
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(start, SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        if (start > 0)
            await reader.ReadLineAsync(ct).ConfigureAwait(false);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            records.Add(line);
        return string.Join('\n', records.TakeLast(lines));
    }

    private static IEnumerable<DiagnosticFinding> Analyze(
        DiagnosticSource source,
        string text,
        string? nextPlay)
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
                    evidence.Add(new DiagnosticEvidence(
                        source.Id,
                        index + 1,
                        Redact(line.Trim(), MaximumExcerptCharacters)));
            }

            if (matches == 0)
                continue;
            yield return new DiagnosticFinding(
                rule.Code,
                rule.Severity,
                rule.Title,
                rule.Detail,
                rule.Next(nextPlay),
                rule.Confidence)
            {
                Evidence = evidence,
            };
        }
    }

    private async Task<IReadOnlyList<DiagnosticFinding>> AnalyzeContentAsync(
        DiagnosticSource source,
        string? nextPlay,
        CancellationToken ct)
    {
        var versions = await game.Content.ListVersionsAsync(ct).ConfigureAwait(false);
        if (versions.Count == 0)
            return [];
        var selected = versions[0];
        var verification = await game.Content.VerifyVersionAsync(
            selected.Id, deep: false, ct).ConfigureAwait(false);
        if (verification.Healthy)
            return [];
        var excerpt = Redact(
            string.Join("; ", verification.Problems), MaximumExcerptCharacters);
        return
        [
            new DiagnosticFinding(
                ContentIntegrityFailed,
                DiagnosticSeverities.Error,
                "Cached server content failed its integrity check",
                $"The most recently used content version ({selected.ForkId} "
                + $"{selected.ForkVersion}) references missing blobs or the database failed its "
                + "integrity check.",
                "rl ss14 repair --yes",
                0.9)
            {
                Evidence = [new DiagnosticEvidence(source.Id, null, excerpt)],
            },
        ];
    }

    private static string Redact(string value, int limit)
    {
        var redacted = SensitiveValue().Replace(value, "$1=[redacted]");
        return redacted.Length <= limit ? redacted : redacted[..limit] + "...";
    }

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            NativeLoaderFailed,
            DiagnosticSeverities.Error,
            "A native engine library failed to load",
            "The built-in host could not load or extract a native library the engine requested. "
                + "The engine archive may be damaged; verify or repair the install.",
            @"\[\s*rook\s*\]\s*native-load-failed|DllNotFoundException|"
                + @"Unable to load (?:shared library|DLL)",
            0.95,
            _ => "rl ss14 repair --yes"),
        new(
            AuthTokenMissing,
            DiagnosticSeverities.Error,
            "The server needs an SS14 account",
            "A launch was refused because the server requires authentication and no usable token "
                + "was selected. Sign in, or launch anonymously only on a server that allows it.",
            @"\bcode=ss14\.auth-(?:required|expired|tfa-required|unconfirmed)\b",
            0.95,
            _ => "rl ss14 account add --username NAME"),
        new(
            DownloadFailed,
            DiagnosticSeverities.Error,
            "An engine or content download failed",
            "The manifest, engine, module or content transfer failed before a session could start. "
                + "The named code distinguishes an unreachable source from a rejected hash or "
                + "signature.",
            @"\bcode=ss14\.(?:manifest-unreachable|download-failed|download-hash|"
                + @"download-signature|download-unverified|download-url|content-manifest-hash|"
                + @"content-protocol|content-no-source|engine-(?:unknown|platform|redirect-loop|"
                + @"redirect-missing|insecure|version-invalid)|module-(?:unknown|platform|version|"
                + @"redirect-loop|redirect-missing|insecure))\b",
            0.95,
            nextPlay => nextPlay ?? "rl ss14 engine list"),
        new(
            ServerConnectionFailed,
            DiagnosticSeverities.Error,
            "The server could not be reached",
            "Resolving the server's /info or /status endpoint failed. Retry, or choose a server "
                + "from the hub list.",
            @"\bcode=ss14\.(?:server-unreachable|hub-unreachable)\b",
            0.95,
            _ => "rl ss14 servers"),
    ];

    [GeneratedRegex(
        @"(?i)\b(access[-_]?token|auth[-_]?token|refresh[-_]?token|authorization|bearer)"
        + @"\b\s*[:=]\s*[^\s,;""]+",
        RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveValue();

    private sealed record DiagnosticRule(
        string Code,
        string Severity,
        string Title,
        string Detail,
        string PatternText,
        double Confidence,
        Func<string?, string?> Next)
    {
        public Regex Pattern { get; } = new(
            PatternText,
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }
}
