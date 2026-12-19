using System.Text;
using System.Text.RegularExpressions;
using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>The read-only diagnostic capability for one HoYo title. It declares the log, crash and
/// install files the descriptor verified, tails each with a byte cap, redacts account material and
/// reports stable causes. It never writes, launches or reaches the network.</summary>
public sealed class HoYoDiagnostics(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery,
    IHoYoPlatform platform) : IDiagnostics
{
    private const int MaximumExcerptCharacters = 300;
    private const int MaximumTailBytes = 256 * 1024;
    private const int MaximumCrashFiles = 256;
    private const int MaximumTailLines = 5_000;

    private static readonly DiagnosticRule[] Rules =
    [
        new(
            "hoyo.log.graphics-driver",
            DiagnosticSeverities.Warning,
            "Graphics driver or device failure",
            "The client log contains a known graphics driver, device-removal or shader fault.",
            @"EXCEPTION_ACCESS_VIOLATION|nvoglv|atio6axx|ig\d+icd|DXGI_ERROR_DEVICE|"
                + @"Vulkan.*(?:error|driver)|D3D11.*(?:error|fail)",
            0.8),
        new(
            "hoyo.log.out-of-memory",
            DiagnosticSeverities.Error,
            "Client ran out of memory",
            "The client could not allocate memory; close other applications or lower the "
                + "in-game quality settings.",
            @"OutOfMemoryException|out of memory|cannot allocate memory|bad_alloc",
            0.9),
        new(
            "hoyo.log.anticheat",
            DiagnosticSeverities.Warning,
            "Anti-cheat module reported a failure",
            "The anti-cheat or integrity component logged a failure; a modified or blocked client "
                + "will not start.",
            @"mhyprot|ACE-BASE|anti-cheat|anti cheat|integrity check failed",
            0.75),
        new(
            "hoyo.log.login",
            DiagnosticSeverities.Warning,
            "Login or network failure",
            "The client reported a failed login, timeout or reset connection.",
            @"failed to connect|connection (?:timed out|reset)|network error|login failed",
            0.7),
    ];

    private static readonly Regex SensitiveValue = new(
        @"(?i)\b(uid|session[-_]?token|access[-_]?token|refresh[-_]?token|authorization|token)\b"
            + @"\s*[:=]\s*[^\s,;""]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly string[] LogSuffixes = [".log", ".txt"];

    private static readonly string[] CrashSuffixes = [".dmp", ".log", ".txt"];

    /// <inheritdoc />
    public string GameId => game.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        RequireInstance(instanceId);
        var install = await ResolveAsync(ct).ConfigureAwait(false);
        return DescribeSources(install);
    }

    /// <inheritdoc />
    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireInstance(request.InstanceId);
        var install = await ResolveAsync(ct).ConfigureAwait(false);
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
                $"{game.DisplayName} declares no diagnostic source '{request.SourceId}' for "
                + $"instance '{request.InstanceId}'.");
        }

        var findings = new List<DiagnosticFinding>();
        var warnings = new List<string>();
        if (install.Problems.Count > 0)
        {
            findings.Add(new DiagnosticFinding(
                "hoyo.install.incomplete",
                DiagnosticSeverities.Error,
                "The install is incomplete",
                string.Join(" ", install.Problems),
                game.VerifyCommand));
        }

        if (install.IsSteam && !install.Located)
        {
            findings.Add(new DiagnosticFinding(
                "hoyo.install.steam-unlocated",
                DiagnosticSeverities.Warning,
                "Steam owns an install with no readable location",
                "The Steam uninstall entry has no InstallLocation, so no local file can be read.",
                game.UpdateCommand));
        }

        var readAny = false;
        var tail = Math.Clamp(request.TailLines, 1, MaximumTailLines);
        foreach (var source in selected)
        {
            ct.ThrowIfCancellationRequested();
            string text;
            try
            {
                text = await ReadTailAsync(source.Path, tail, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                warnings.Add($"{source.DisplayName ?? source.Id}: {exception.Message}");
                continue;
            }

            readAny = true;
            findings.AddRange(Analyze(source, text));
        }

        if (readAny && findings.Count == 0)
        {
            findings.Add(new DiagnosticFinding(
                "hoyo.log.healthy",
                DiagnosticSeverities.Info,
                "No known failure signature was found",
                "The declared logs were read and none matched a known cause; this is not proof "
                    + "that the client is healthy.",
                Confidence: 0.5));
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

    private void RequireInstance(string instanceId)
    {
        if (string.Equals(instanceId, game.InstanceId, StringComparison.OrdinalIgnoreCase))
            return;
        throw new DiagnosticException(
            DiagnosticErrorCodes.NoInstance,
            $"{game.DisplayName} has no instance '{instanceId}'; it publishes the single install "
            + $"instance '{game.InstanceId}'.");
    }

    private async Task<HoYoInstall> ResolveAsync(CancellationToken ct)
    {
        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        return result.Install
            ?? throw new DiagnosticException(
                DiagnosticErrorCodes.NoInstance,
                $"{game.DisplayName} was not found, so it has no instance to diagnose. Point Rook "
                + "at the install with: " + game.SetupCommand);
    }

    private IReadOnlyList<DiagnosticSource> DescribeSources(HoYoInstall install)
    {
        var sources = new List<DiagnosticSource>();
        var profile = platform.UserProfile;

        var profileRoot = string.IsNullOrWhiteSpace(profile)
            ? null
            : Path.GetFullPath(profile);
        if (Under(profile, game.LogDirectorySegments) is { } logDirectory)
        {
            if (game.LogFileNames.Count > 0)
            {
                var index = 0;
                foreach (var name in game.LogFileNames)
                {
                    var path = Path.Combine(logDirectory, name);
                    if (File.Exists(path))
                    {
                        sources.Add(new DiagnosticSource(
                            index == 0 ? "session-log" : index == 1 ? "game-log" : $"game-log-{index}",
                            index == 0
                                ? DiagnosticSourceKinds.SessionLog
                                : DiagnosticSourceKinds.GameLog,
                            path,
                            name)
                        {
                            Root = profileRoot,
                        });
                    }

                    index++;
                }
            }
            else if (Newest(logDirectory, LogSuffixes) is { } newest)
            {
                sources.Add(new DiagnosticSource(
                    "session-log",
                    DiagnosticSourceKinds.SessionLog,
                    newest,
                    Path.GetFileName(newest))
                {
                    Root = profileRoot,
                });
            }
        }

        if (Under(profile, game.CrashDirectorySegments) is { } crashDirectory)
        {
            var newest = game.CrashFilePrefix is { Length: > 0 } prefix
                ? NewestWithPrefix(crashDirectory, prefix)
                : Newest(crashDirectory, CrashSuffixes);
            if (newest is not null)
            {
                sources.Add(new DiagnosticSource(
                    "crash-report",
                    DiagnosticSourceKinds.CrashReport,
                    newest,
                    Path.GetFileName(newest))
                {
                    Root = profileRoot,
                });
            }
        }

        if (install.Located)
        {
            var installRoot = Path.GetFullPath(install.Root!);
            var index = 0;
            foreach (var name in game.InstallLogFileNames)
            {
                var path = Path.Combine(install.Root!, name);
                if (!File.Exists(path))
                {
                    index++;
                    continue;
                }

                sources.Add(new DiagnosticSource(
                    index == 0 ? "install-log" : $"install-log-{index}",
                    DiagnosticSourceKinds.GameLog,
                    path,
                    name)
                {
                    Root = installRoot,
                });
                index++;
            }
        }

        if (install.ConfigPath is { } config && File.Exists(config))
        {
            sources.Add(new DiagnosticSource(
                "config",
                DiagnosticSourceKinds.Config,
                config,
                game.ConfigFileName)
            {
                Root = install.Located ? Path.GetFullPath(install.Root!) : null,
            });
        }

        return sources;
    }

    private static IEnumerable<DiagnosticFinding> Analyze(DiagnosticSource source, string text)
    {
        var lines = text.Split('\n');
        foreach (var rule in Rules)
        {
            var match = Array.FindIndex(lines, line => rule.Pattern.IsMatch(line));
            if (match < 0)
                continue;

            yield return new DiagnosticFinding(
                rule.Code,
                rule.Severity,
                rule.Title,
                rule.Detail,
                Next: null,
                Confidence: rule.Confidence)
            {
                Evidence =
                [
                    new DiagnosticEvidence(source.Id, match + 1, Redact(lines[match])),
                ],
            };
        }
    }

    private static async Task<string> ReadTailAsync(
        string path,
        int tailLines,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite,
            bufferSize: 4096,
            useAsync: true);
        var length = stream.Length;
        var start = Math.Max(0, length - MaximumTailBytes);
        stream.Seek(start, SeekOrigin.Begin);
        var buffer = new byte[length - start];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (count == 0)
                break;
            read += count;
        }

        var text = Encoding.UTF8.GetString(buffer, 0, read).Replace("\r\n", "\n");
        var lines = text.Split('\n');
        return string.Join('\n', lines.TakeLast(tailLines));
    }

    private static string Redact(string value)
    {
        var cleaned = SensitiveValue.Replace(value, "$1: [redacted]").Trim();
        return cleaned.Length <= MaximumExcerptCharacters
            ? cleaned
            : cleaned[..MaximumExcerptCharacters].TrimEnd() + "…";
    }

    private static string? Under(string? root, IReadOnlyList<string> segments) =>
        string.IsNullOrWhiteSpace(root) || segments.Count == 0
            ? null
            : Path.Combine([root, .. segments]);

    private static string? Newest(string directory, IReadOnlyList<string> suffixes)
    {
        if (!Directory.Exists(directory))
            return null;
        try
        {
            string? newest = null;
            var newestTime = DateTime.MinValue;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (!suffixes.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    continue;
                var time = File.GetLastWriteTimeUtc(file);
                if (time <= newestTime)
                    continue;
                newest = file;
                newestTime = time;
            }

            return newest;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? NewestWithPrefix(string directory, string prefix)
    {
        if (!Directory.Exists(directory))
            return null;
        try
        {
            var candidates = Directory
                .EnumerateFiles(directory, prefix + "*", SearchOption.TopDirectoryOnly)
                .Take(MaximumCrashFiles)
                .ToList();
            foreach (var nested in Directory
                         .EnumerateDirectories(directory, prefix + "*", SearchOption.TopDirectoryOnly)
                         .Take(16))
            {
                candidates.AddRange(Directory
                    .EnumerateFiles(nested, "*", SearchOption.AllDirectories)
                    .Take(MaximumCrashFiles));
            }

            return candidates.Count == 0
                ? null
                : candidates.MaxBy(File.GetLastWriteTimeUtc);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record DiagnosticRule(
        string Code,
        string Severity,
        string Title,
        string Detail,
        string PatternText,
        double Confidence)
    {
        public Regex Pattern { get; } = new(
            PatternText,
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }
}
