using System.Text.RegularExpressions;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Diagnostics;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's diagnostic capability. It declares the logs and crash reports the launcher
/// already knows, reads bounded tails, and recognizes the failure causes a person can act on:
/// Java mismatch, mod resolution, Mixin, OptiFine/Forge, memory, GPU driver and corrupt worlds.
/// The platform owns the report shape and caps; this adapter never writes, launches or fetches.</summary>
internal sealed class MinecraftDiagnosticGame(
    MinecraftPlugin minecraft,
    KernelWorkspace workspace) : IDiagnostics
{
    private const int MaximumExcerptCharacters = 300;
    private const int MaximumEvidencePerFinding = 3;

    private static readonly Regex SensitiveValue = new(
        @"(?i)\b(accessToken|clientToken|refreshToken|authorization|auth_uuid|clientId)\b\s*[:=]\s*(?!Bearer\b)[^\s,;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>JVM launch arguments separate a sensitive key from its value with whitespace
    /// (<c>--accessToken 0abc</c>), which the assignment form above never matches.</summary>
    private static readonly Regex SensitiveArgument = new(
        @"(?i)(?<!\w)(?<key>-{0,2}(?:accessToken|clientToken|refreshToken|auth_uuid|clientId))\b\s+[""']?[^\s""',;]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SensitiveBearer = new(
        @"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            "minecraft.java.incompatible",
            DiagnosticSeverities.Error,
            "Java version does not match",
            "The game or a mod was compiled for a different Java runtime than the one selected.",
            @"UnsupportedClassVersionError|compiled by a more recent version of the Java Runtime|"
                + @"Java \d+ is required|requires Java \d+",
            0.95),
        new(
            "minecraft.mod.missing",
            DiagnosticSeverities.Error,
            "Missing mod dependency",
            "A mod's required dependency is absent or a required mod could not be resolved.",
            @"Missing or unsupported mandatory dependencies|Failed to resolve mod|"
                + @"Mod resolution (?:failed|encountered)|requires .* which is missing",
            0.9),
        new(
            "minecraft.mod.duplicate",
            DiagnosticSeverities.Warning,
            "Duplicate mod",
            "Two copies of the same mod id were found; one will shadow the other.",
            @"Duplicate mod|Found duplicate mod|duplicate mod id",
            0.9),
        new(
            "minecraft.mixin.failed",
            DiagnosticSeverities.Error,
            "Mixin failed to apply",
            "A mod's Mixin transformation failed, which usually names the offending mod in the log.",
            @"Mixin apply failed|MixinTransformerError|Mixin.*(?:apply|transform).*failed",
            0.9),
        new(
            "minecraft.optifine.conflict",
            DiagnosticSeverities.Error,
            "OptiFine conflicts with Forge or Mixin",
            "OptiFine and Forge/Mixin are present in the same failure; use one rendering path.",
            @"OptiFine.*(?:Forge|Mixin)|(?:Forge|Mixin).*OptiFine",
            0.8),
        new(
            "minecraft.memory.out-of-memory",
            DiagnosticSeverities.Error,
            "Java heap exhausted",
            "The JVM ran out of memory; raise the instance heap or remove memory-heavy mods.",
            @"OutOfMemoryError|GC overhead limit exceeded|insufficient memory",
            0.95),
        new(
            "minecraft.gpu.driver",
            DiagnosticSeverities.Warning,
            "Graphics driver failure",
            "The log contains a native access violation or a known OpenGL driver fault.",
            @"EXCEPTION_ACCESS_VIOLATION|nvoglv|atio6axx|ig\d+icd|OpenGL.*driver|GL_INVALID",
            0.8),
        new(
            "minecraft.world.corrupt",
            DiagnosticSeverities.Error,
            "World data cannot be read",
            "A region, chunk or level file failed validation; restore a save snapshot before editing.",
            @"Region file .* is corrupted|Chunk file .* is corrupted|Failed to load level|"
                + @"level\.dat.*(?:corrupt|invalid)",
            0.85),
    ];

    /// <inheritdoc />
    public string GameId => MinecraftReadiness.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var (_, root) = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await DescribeSourcesAsync(root, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (_, root) = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        var declared = await DescribeSourcesAsync(root, ct).ConfigureAwait(false);
        var selected = string.IsNullOrWhiteSpace(request.SourceId)
            ? declared
            : declared.Where(source => string.Equals(
                    source.Id, request.SourceId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        if (!string.IsNullOrWhiteSpace(request.SourceId) && selected.Count == 0)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoSource,
                $"Minecraft declares no diagnostic source '{request.SourceId}' for instance "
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
                text = await ReadAsync(root, source, request.TailLines, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PathSafetyException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
                continue;
            }

            findings.AddRange(Analyze(source, text, request.InstanceId));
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

    private async Task<(MinecraftInstance Instance, string Root)> ResolveAsync(
        string instanceId,
        CancellationToken ct)
    {
        var instance = await new MinecraftInstanceRegistry(minecraft.ActiveStore)
            .GetAsync(instanceId, ct)
            .ConfigureAwait(false);
        if (instance is null)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"Minecraft instance '{instanceId}' does not exist.");
        }

        return (instance, PathSafety.CombineWithin(workspace.World, instance.StorageRoot));
    }

    private static Task<IReadOnlyList<DiagnosticSource>> DescribeSourcesAsync(
        string root,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sources = new List<DiagnosticSource>(4);
        var logs = MinecraftDiagnostics.ListLogs(root);
        var latest = logs.FirstOrDefault();
        if (latest is not null)
        {
            sources.Add(new DiagnosticSource(
                "log",
                DiagnosticSourceKinds.SessionLog,
                Path.Combine(root, "logs", latest.Name),
                latest.Name));
        }

        var debug = logs.FirstOrDefault(log =>
            string.Equals(log.Name, "debug.log", StringComparison.OrdinalIgnoreCase));
        if (debug is not null
            && !string.Equals(debug.Name, latest?.Name, StringComparison.OrdinalIgnoreCase))
        {
            sources.Add(new DiagnosticSource(
                "debug-log",
                DiagnosticSourceKinds.GameLog,
                Path.Combine(root, "logs", debug.Name),
                debug.Name));
        }

        if (MinecraftDiagnostics.ListCrashes(root).FirstOrDefault() is { } crash)
        {
            sources.Add(new DiagnosticSource(
                "crash",
                DiagnosticSourceKinds.CrashReport,
                Path.Combine(root, "crash-reports", crash.File),
                crash.File));
        }

        if (NewestFatalError(root) is { } fatal)
        {
            sources.Add(new DiagnosticSource(
                "hs-err",
                DiagnosticSourceKinds.System,
                fatal,
                Path.GetFileName(fatal)));
        }

        return Task.FromResult<IReadOnlyList<DiagnosticSource>>(sources);
    }

    private static string? NewestFatalError(string root)
    {
        if (!Directory.Exists(root))
            return null;
        string? newest = null;
        var newestWrite = DateTime.MinValue;
        foreach (var candidate in Directory.EnumerateFiles(root, "hs_err_pid*.log"))
        {
            try
            {
                var file = MinecraftDiagnostics.ResolveWithin(root, candidate);
                var written = File.GetLastWriteTimeUtc(file);
                if (written <= newestWrite)
                    continue;
                newest = file;
                newestWrite = written;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PathSafetyException)
            {
                // A fatal-error file that vanished or points outside the instance is ignored.
            }
        }
        return newest;
    }

    private static async Task<string> ReadAsync(
        string root,
        DiagnosticSource source,
        int tailLines,
        CancellationToken ct)
    {
        var name = Path.GetFileName(source.Path);
        if (string.Equals(source.Kind, DiagnosticSourceKinds.SessionLog, StringComparison.Ordinal)
            || string.Equals(source.Kind, DiagnosticSourceKinds.GameLog, StringComparison.Ordinal))
        {
            var tail = await MinecraftDiagnostics.ReadLogAsync(
                    root, name, tailLines, ct: ct)
                .ConfigureAwait(false);
            return tail.Content;
        }

        if (string.Equals(source.Kind, DiagnosticSourceKinds.CrashReport, StringComparison.Ordinal))
        {
            var excerpt = MinecraftDiagnostics.ReadCrashExcerpt(root, name);
            return Tail(excerpt, tailLines);
        }

        return await MinecraftDiagnostics.ReadFileTailAsync(root, source.Path, tailLines, ct)
            .ConfigureAwait(false);
    }

    private static string Tail(string text, int lines)
    {
        var all = text.ReplaceLineEndings("\n").Split('\n');
        return string.Join('\n', all.TakeLast(lines));
    }

    private static IEnumerable<DiagnosticFinding> Analyze(
        DiagnosticSource source,
        string text,
        string instanceId)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        foreach (var rule in Rules)
        {
            var evidence = new List<DiagnosticEvidence>(MaximumEvidencePerFinding);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (string.IsNullOrWhiteSpace(line) || !rule.Pattern.IsMatch(line))
                    continue;

                var excerpt = Redact(line.Trim());
                evidence.Add(new DiagnosticEvidence(
                    source.Id,
                    index + 1,
                    excerpt.Length <= MaximumExcerptCharacters
                        ? excerpt
                        : excerpt[..MaximumExcerptCharacters] + "…"));
                if (evidence.Count >= MaximumEvidencePerFinding)
                    break;
            }

            if (evidence.Count == 0)
                continue;

            yield return new DiagnosticFinding(
                rule.Code,
                rule.Severity,
                rule.Title,
                rule.Detail,
                Next(rule.Code, instanceId),
                rule.Confidence)
            {
                Evidence = evidence,
            };
        }
    }

    private static string Next(string code, string instanceId) => code switch
    {
        "minecraft.java.incompatible" => $"rl minecraft java doctor --instance {instanceId}",
        "minecraft.mod.missing" or "minecraft.mod.duplicate"
            or "minecraft.mixin.failed" or "minecraft.optifine.conflict"
            => $"rl minecraft mod list --instance {instanceId}",
        "minecraft.memory.out-of-memory" => $"rl minecraft instance show {instanceId}",
        "minecraft.world.corrupt" => "rl saves list",
        _ => "rl minecraft crash list",
    };

    private static string Redact(string value)
    {
        var redacted = SensitiveBearer.Replace(value, "Bearer ***");
        redacted = SensitiveValue.Replace(redacted, match => match.Groups[1].Value + "=***");
        return SensitiveArgument.Replace(
            redacted, match => match.Groups["key"].Value + "=***");
    }

    private sealed record DiagnosticRule(
        string Code,
        string Severity,
        string Title,
        string Detail,
        string PatternText,
        double Confidence)
    {
        internal Regex Pattern { get; } = new(
            PatternText,
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
