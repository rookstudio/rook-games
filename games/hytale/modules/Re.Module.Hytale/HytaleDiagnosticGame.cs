using System.Globalization;
using System.Text.RegularExpressions;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's diagnostic capability. It declares the client log, crash report and the
/// newest supervised launch output the launcher can read, tails them with a byte cap, redacts
/// session material and recognizes the failures a person can act on. It never writes, launches or
/// reaches the network.</summary>
internal sealed class HytaleDiagnosticGame(
    HytaleGame game,
    ILaunchSessionOutputs? launchOutputs = null) : IDiagnostics
{
    private const string LaunchOutputSourceId = "launch-output";
    private const string LaunchFailureCode = "hytale.launch.failed";

    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;
    private const int MaximumTailBytes = 256 * 1024;
    private const int MaximumScannedSources = 256;

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            "hytale.java.incompatible",
            DiagnosticSeverities.Error,
            "Java version does not match",
            "Hytale needs Java 25 or newer; the client or a mod reported a class or runtime version mismatch.",
            @"UnsupportedClassVersionError|requires Java 25|Java 25 or newer|class file version",
            0.95,
            "rl hytale java install --allow-download"),
        new(
            "hytale.assets.missing",
            DiagnosticSeverities.Error,
            "Client assets are missing",
            "The client could not read Assets.zip or Client/Assets; the install is incomplete.",
            @"Assets\.zip.*(?:missing|not found|open)|Client[/\\]Assets.*(?:missing|not found)|"
                + @"asset (?:bundle|archive) .* (?:missing|not found)",
            0.9,
            "rl hytale install --force --allow-download"),
        new(
            "hytale.mod.dependency",
            DiagnosticSeverities.Error,
            "Mod dependency is missing",
            "A mod declared a required dependency that is not installed or has the wrong version.",
            @"Missing (?:required )?dependency|required dependency|Could not (?:load|resolve) mod|"
                + @"manifest\.json.*(?:invalid|missing)|plugin .* requires",
            0.9,
            "rl hytale mods list"),
        new(
            "hytale.session.expired",
            DiagnosticSeverities.Warning,
            "Game session was rejected",
            "The client reported an expired or rejected online session; sign in again or play offline.",
            @"SESSION EXPIRED|session (?:token|expired)|auth-mode authenticated|"
                + @"401 Unauthorized|invalid identity",
            0.85,
            "rl account login hytale"),
        new(
            "hytale.memory.out-of-memory",
            DiagnosticSeverities.Error,
            "Java heap exhausted",
            "The client JVM ran out of memory; close other applications or reduce the loaded content.",
            @"OutOfMemoryError|Java heap space|GC overhead limit exceeded",
            0.95,
            null),
        new(
            "hytale.gpu.driver",
            DiagnosticSeverities.Warning,
            "Graphics driver failure",
            "The log contains a native access violation or a known OpenGL, Vulkan or driver fault.",
            @"EXCEPTION_ACCESS_VIOLATION|nvoglv|atio6axx|ig\d+icd|OpenGL.*(?:error|driver)|"
                + @"Vulkan.*(?:error|driver)|GL_INVALID",
            0.8,
            null),
        new(
            "hytale.world.corrupt",
            DiagnosticSeverities.Error,
            "World data cannot be read",
            "A save failed validation; restore a save snapshot before editing the world.",
            @"(?:world|save|chunk).*(?:corrupt|invalid|failed to load)|CorruptedSaveException",
            0.85,
            "rl saves list --game eco:hytale"),
    ];

    private static readonly Regex SensitiveValue = new(
        @"(?i)\b(identity[-_]?token|session[-_]?token|access[-_]?token|refresh[-_]?token|"
            + @"authorization|bearer)\b\s*[:=]\s*[^\s,;""]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public string GameId => HytaleGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var output = await LatestOutputAsync(instance.Id, ct).ConfigureAwait(false);
        return DescribeSources(instance, output);
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        var output = await LatestOutputAsync(instance.Id, ct).ConfigureAwait(false);
        var declared = DescribeSources(instance, output);
        var selected = string.IsNullOrWhiteSpace(request.SourceId)
            ? declared
            : declared.Where(source => string.Equals(
                    source.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        var metadataOnlyLaunchOutput = output is not null
            && string.Equals(
                request.SourceId, LaunchOutputSourceId, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(request.SourceId)
            && selected.Count == 0
            && !metadataOnlyLaunchOutput)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Hytale declares no diagnostic source '{request.SourceId}' for instance "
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

            findings.AddRange(Analyze(source, text));
        }

        if (output is not null
            && (string.IsNullOrWhiteSpace(request.SourceId)
                || string.Equals(
                    request.SourceId, LaunchOutputSourceId, StringComparison.OrdinalIgnoreCase)))
        {
            var launchFinding = await LaunchFindingAsync(
                    output, request.TailLines, warnings, ct)
                .ConfigureAwait(false);
            if (launchFinding is not null)
                findings.Add(launchFinding);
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

    private async Task<HytaleInstance> ResolveAsync(string instanceId, CancellationToken ct)
    {
        try
        {
            return await game.InstanceByIdAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (HytaleInstanceNotFoundException)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"Hytale instance '{instanceId}' does not exist.");
        }
    }

    private async Task<LaunchSessionOutput?> LatestOutputAsync(
        string instanceId,
        CancellationToken ct)
    {
        if (launchOutputs is null)
            return null;
        try
        {
            return await launchOutputs.LatestAsync(GameId, instanceId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Launch output is display evidence; a broken source must not hide the log sources.
            return null;
        }
    }

    private static IReadOnlyList<DiagnosticSource> DescribeSources(
        HytaleInstance instance,
        LaunchSessionOutput? output)
    {
        var userData = Path.GetFullPath(instance.UserDataDirectory);
        var gameDirectory = Path.GetFullPath(instance.GameDirectory);
        var gameLogs = Files(Path.Combine(userData, "Logs"), "*.log")
            .Concat(Files(Path.Combine(userData, "Logs"), "*.txt"))
            .Select(path => (Path: path, Kind: DiagnosticSourceKinds.SessionLog))
            .OrderByDescending(item => LastWrite(item.Path))
            .Take(MaximumScannedSources)
            .ToArray();
        var crashReports = Files(Path.Combine(userData, "CrashReports"), "*.log")
            .Concat(Files(Path.Combine(userData, "CrashReports"), "*.txt"))
            .Concat(Files(Path.Combine(userData, "Crashes"), "*.log"))
            .Concat(Files(Path.Combine(userData, "Crashes"), "*.txt"))
            .Select(path => (Path: path, Kind: DiagnosticSourceKinds.CrashReport))
            .OrderByDescending(item => LastWrite(item.Path))
            .Take(MaximumScannedSources)
            .ToArray();
        // JVM fatal logs land in the working directory, not UserData. They are the only evidence
        // when the client dies before its own log is flushed.
        var system = FilesTop(gameDirectory, "hs_err_pid*.log")
            .Concat(FilesTop(Path.GetFullPath(instance.GameDirectory), "replay_pid*.log"))
            .OrderByDescending(LastWrite)
            .Take(8)
            .Select(path => (Path: path, Kind: DiagnosticSourceKinds.System))
            .ToArray();

        var sources = new List<DiagnosticSource>(3);
        if (gameLogs.Length > 0)
        {
            sources.Add(new DiagnosticSource(
                "latest-log",
                DiagnosticSourceKinds.SessionLog,
                gameLogs[0].Path,
                "Newest client log")
            {
                Root = userData,
            });
        }

        if (crashReports.Length > 0)
        {
            sources.Add(new DiagnosticSource(
                "crash-report",
                DiagnosticSourceKinds.CrashReport,
                crashReports[0].Path,
                "Newest crash report")
            {
                Root = userData,
            });
        }

        if (system.Length > 0)
        {
            sources.Add(new DiagnosticSource(
                "jvm-crash",
                DiagnosticSourceKinds.System,
                system[0].Path,
                "Newest JVM fatal or replay log")
            {
                Root = gameDirectory,
            });
        }

        if (output is { Path: { Length: > 0 } path } && File.Exists(path))
        {
            sources.Add(new DiagnosticSource(
                LaunchOutputSourceId,
                DiagnosticSourceKinds.SessionOutput,
                Path.GetFullPath(path),
                "Supervised launch output"));
        }

        return sources;
    }

    private static async Task<DiagnosticFinding?> LaunchFindingAsync(
        LaunchSessionOutput output,
        int tailLines,
        List<string> warnings,
        CancellationToken ct)
    {
        var failed = output.ExitCode is { } exitCode
            ? exitCode != 0
            : !string.IsNullOrWhiteSpace(output.Error);
        if (!failed)
            return null;

        var excerpt = string.Empty;
        if (!string.IsNullOrWhiteSpace(output.Path) && File.Exists(output.Path))
        {
            try
            {
                var text = await ReadTailAsync(output.Path, tailLines, ct).ConfigureAwait(false);
                excerpt = TailExcerpt(text);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"Supervised launch output: {exception.Message}");
            }
        }

        var exit = output.ExitCode is { } code
            ? $"exit code {code.ToString(CultureInfo.InvariantCulture)}"
            : $"no exit code ({Redact(output.Error!, MaximumExcerptCharacters)})";
        var detail = $"The last supervised Hytale launch ended with {exit}.";
        if (excerpt.Length > 0)
            detail += $" Launch output tail: {excerpt}";
        else if (output.ExitCode is not null && !string.IsNullOrWhiteSpace(output.Error))
            detail += $" Error: {Redact(output.Error, MaximumExcerptCharacters)}";

        IReadOnlyList<DiagnosticEvidence> evidence = excerpt.Length == 0
            ? []
            : [new DiagnosticEvidence(LaunchOutputSourceId, null, excerpt)];
        return new DiagnosticFinding(
            LaunchFailureCode,
            DiagnosticSeverities.Error,
            "The last supervised Hytale launch failed",
            detail,
            "rl hytale play")
        {
            Evidence = evidence,
        };
    }

    private static string TailExcerpt(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var trimmed = text.TrimEnd();
        if (trimmed.Length <= MaximumExcerptCharacters)
            return Redact(trimmed, MaximumExcerptCharacters);
        var start = Math.Max(0, trimmed.Length - MaximumExcerptCharacters);
        var excerpt = trimmed[start..];
        var newline = excerpt.IndexOf('\n');
        if (newline is > 0 and < 32)
            excerpt = excerpt[(newline + 1)..];
        return Redact(excerpt.TrimStart(), MaximumExcerptCharacters);
    }

    private static IEnumerable<string> Files(string directory, string pattern)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, pattern, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    MaxRecursionDepth = 4,
                }).ToArray()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Direct-child JVM crash files; the client tree is too large for a recursive walk
    /// on every diagnostic read.</summary>
    private static IEnumerable<string> FilesTop(string directory, string pattern)
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, pattern, new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }).ToArray()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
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

    private static IEnumerable<DiagnosticFinding> Analyze(DiagnosticSource source, string text)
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
                rule.Next,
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
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }
}
