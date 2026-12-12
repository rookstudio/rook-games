using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using Re.GameKit;

namespace Re.Eco.Minecraft.Diagnostics;

/// <summary>One file under an instance's <c>logs</c> directory.</summary>
internal sealed record MinecraftLogFile(string Name, long SizeBytes, DateTimeOffset ModifiedUtc);

/// <summary>The requested tail of one log file. A file with more lines than requested is marked
/// truncated so a surface can say "showing the last N lines" without lying about the whole file.
/// Entries carry the shared parsed level so a surface never infers it from the file name.</summary>
internal sealed record MinecraftLogTail(
    string Name,
    IReadOnlyList<LogRecord> Entries,
    IReadOnlyDictionary<LogLevel, int> Levels,
    bool Truncated,
    long NextOffset,
    bool Reset = false)
{
    /// <summary>The number of returned entries.</summary>
    public int Lines => Entries.Count;

    /// <summary>The plain-text projection used by the current panel and existing callers.</summary>
    public string Content => string.Join('\n', Entries.Select(entry => entry.Text));
}

/// <summary>The launcher-relevant fields of one crash report. The full report stays on disk; this is
/// the projection a list and a one-screen detail read.</summary>
internal sealed record MinecraftCrashReport(
    string File,
    string? Description,
    string? Time,
    string? MinecraftVersion,
    string? Cause,
    string? TopFrame,
    long SizeBytes,
    DateTimeOffset ModifiedUtc);

/// <summary>Reads the diagnostics Minecraft itself writes: <c>logs/latest.log</c> and the rotated
/// archives, plus <c>crash-reports/*.txt</c>. It is deliberately read-only and bounded: no file is
/// created, a gzip log is decompressed through the same byte budget as a plain one, and a malformed
/// crash report still becomes a row rather than failing the listing.</summary>
internal static partial class MinecraftDiagnostics
{
    private const int MaxLogTailLines = 5_000;
    private const int MaxCrashBytes = 256 * 1024;

    /// <summary>The most decompressed bytes one tail read may consume. A gzip bomb and a truncated
    /// read both stop here instead of tying up the command or the diagnostic run.</summary>
    private const long MaxLogBytes = 64L << 20;

    /// <summary>The most characters kept from one line. Minecraft occasionally emits a single
    /// enormous line (a serialized packet, a stack of nested data); it is capped rather than read
    /// whole.</summary>
    private const int MaxLogLineChars = 64 * 1024;

    /// <summary>For an uncompressed log only this many trailing bytes are read, so a multi-gigabyte
    /// <c>debug.log</c> costs a seek and a bounded scan rather than a full pass.</summary>
    private const long MaxPlainTailBytes = 16L << 20;

    /// <summary>Lists log files, newest first. The directory may be absent, which is not an error.
    /// A file whose metadata cannot be read (a dangling link, a race with rotation) is skipped so one
    /// entry never fails the listing.</summary>
    public static IReadOnlyList<MinecraftLogFile> ListLogs(string instanceRoot)
    {
        var directory = Path.Combine(instanceRoot, "logs");
        if (!Directory.Exists(directory))
            return [];
        var logs = new List<MinecraftLogFile>();
        foreach (var candidate in Directory.EnumerateFiles(directory))
        {
            if (!IsLogFile(candidate))
                continue;
            try
            {
                var file = ResolveWithin(instanceRoot, candidate);
                var info = new FileInfo(file);
                logs.Add(new MinecraftLogFile(
                    Path.GetFileName(file),
                    info.Length,
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PathSafetyException)
            {
                // A log that vanished or resolves outside the instance is not part of its listing.
            }
        }

        return logs
            .OrderByDescending(file => file.ModifiedUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads the last <paramref name="lines"/> lines of one log, defaulting to the newest
    /// log. The shared reader owns the plain tail window, the gzip decompression budget, the
    /// per-line cap, literal and exact-level filters, and line parsing.</summary>
    public static async Task<MinecraftLogTail> ReadLogAsync(
        string instanceRoot,
        string? name,
        int lines,
        string? grep = null,
        string? level = null,
        long? cursor = null,
        CancellationToken ct = default)
    {
        if (lines <= 0 || lines > MaxLogTailLines)
            throw new ArgumentOutOfRangeException(
                nameof(lines), $"A log tail must be between 1 and {MaxLogTailLines} lines.");
        var directory = Path.Combine(instanceRoot, "logs");
        var file = ResolveLog(directory, name);
        if (!File.Exists(file))
            throw new FileNotFoundException($"Log '{name ?? "latest.log"}' does not exist.", file);
        file = ResolveWithin(instanceRoot, file);

        LogLevel? exact = null;
        if (!string.IsNullOrWhiteSpace(level))
        {
            if (!LogLevelParser.TryParse(level, out var parsed))
            {
                throw new ArgumentException(
                    "--level must be TRACE, DEBUG, INFO, WARN, ERROR or FATAL.",
                    nameof(level));
            }

            exact = parsed;
        }

        var options = new LogTailOptions
        {
            Lines = lines,
            MaxBytes = MaxPlainTailBytes,
            MaxDecompressedBytes = MaxLogBytes,
            MaxLineCharacters = MaxLogLineChars,
            Filter = grep,
            ExactLevel = exact,
        };
        var tail = cursor is { } offset
            ? await LogTailReader.ReadSinceAsync(
                file, new LogCursor(offset), options, ct).ConfigureAwait(false)
            : await LogTailReader.ReadAsync(file, options, ct).ConfigureAwait(false);
        return Map(file, tail);
    }

    /// <summary>Follows one plain log from the current end, yielding each non-empty batch of new
    /// complete lines. Gzip logs are refused because they have no stable byte cursor.</summary>
    public static async IAsyncEnumerable<MinecraftLogTail> FollowLogAsync(
        string instanceRoot,
        string? name,
        string? grep = null,
        string? level = null,
        long? cursor = null,
        TimeSpan? interval = null,
        int lines = 2000,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var directory = Path.Combine(instanceRoot, "logs");
        var explicitName = !string.IsNullOrWhiteSpace(name);
        var file = ResolveLog(directory, name);
        if (!File.Exists(file))
            throw new FileNotFoundException($"Log '{name ?? "latest.log"}' does not exist.", file);
        file = ResolveWithin(instanceRoot, file);
        if (file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A gzip log cannot be followed; choose a plain log.");
        if (lines <= 0 || lines > MaxLogTailLines)
            throw new ArgumentOutOfRangeException(
                nameof(lines), $"A log follow must be between 1 and {MaxLogTailLines} lines.");

        LogLevel? exact = null;
        if (!string.IsNullOrWhiteSpace(level))
        {
            if (!LogLevelParser.TryParse(level, out var parsed))
                throw new ArgumentException(
                    "--level must be TRACE, DEBUG, INFO, WARN, ERROR or FATAL.",
                    nameof(level));
            exact = parsed;
        }

        var options = new LogTailOptions
        {
            Lines = lines,
            MaxBytes = MaxPlainTailBytes,
            MaxLineCharacters = MaxLogLineChars,
            Filter = grep,
            ExactLevel = exact,
        };
        var poll = interval ?? TimeSpan.FromSeconds(1);
        if (poll <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "A follow interval must be positive.");
        var offset = cursor ?? new FileInfo(file).Length;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!explicitName)
            {
                var newest = ResolveLog(directory, null);
                if (File.Exists(newest))
                {
                    newest = ResolveWithin(instanceRoot, newest);
                    if (!string.Equals(newest, file, PathComparison))
                    {
                        if (newest.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ArgumentException(
                                "A gzip log cannot be followed; choose a plain log.");
                        }

                        file = newest;
                        offset = 0;
                        yield return new MinecraftLogTail(
                            Path.GetFileName(file),
                            [],
                            new Dictionary<LogLevel, int>(),
                            false,
                            0,
                            true);
                    }
                }
            }

            var tail = await LogTailReader.ReadSinceAsync(
                file, new LogCursor(offset), options, ct).ConfigureAwait(false);
            offset = tail.NextOffset;
            if (tail.Records.Count > 0)
                yield return Map(file, tail);
            await Task.Delay(poll, ct).ConfigureAwait(false);
        }
    }

    private static MinecraftLogTail Map(string file, LogTail tail)
    {
        var entries = tail.Records
            .Select(record => record with { Text = LogRedactor.Redact(record.Text) })
            .ToArray();
        return new MinecraftLogTail(
            Path.GetFileName(file),
            entries,
            tail.LevelCounts,
            tail.Truncated || tail.TotalLines > tail.Records.Count,
            tail.NextOffset);
    }

    /// <summary>Reads the trailing lines of one plain text file inside the instance through the
    /// shared bounded reader. It is used for a JVM fatal-error file so <c>doctor</c> cannot pull an
    /// unbounded file into its report.</summary>
    public static async Task<string> ReadFileTailAsync(
        string instanceRoot,
        string path,
        int lines,
        CancellationToken ct = default)
    {
        if (lines <= 0 || lines > MaxLogTailLines)
            throw new ArgumentOutOfRangeException(
                nameof(lines), $"A text tail must be between 1 and {MaxLogTailLines} lines.");
        var file = ResolveWithin(instanceRoot, path);
        if (!File.Exists(file))
            throw new FileNotFoundException($"'{path}' does not exist.", file);
        var tail = await LogTailReader.ReadAsync(
            file,
            new LogTailOptions
            {
                Lines = lines,
                MaxBytes = MaxPlainTailBytes,
                MaxDecompressedBytes = MaxLogBytes,
                MaxLineCharacters = MaxLogLineChars,
            },
            ct).ConfigureAwait(false);
        return string.Join(
            '\n',
            tail.Records.Select(record => LogRedactor.Redact(record.Text)));
    }

    private static bool IsLogFile(string file) =>
        file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>Lists crash reports newest first, reading only their headers for the summary. A file
    /// whose metadata or header cannot be read, or whose link resolves outside the instance, is
    /// skipped rather than failing the listing. The files themselves stay untouched.</summary>
    public static IReadOnlyList<MinecraftCrashReport> ListCrashes(string instanceRoot)
    {
        var directory = Path.Combine(instanceRoot, "crash-reports");
        if (!Directory.Exists(directory))
            return [];
        var reports = new List<MinecraftCrashReport>();
        foreach (var candidate in Directory.EnumerateFiles(directory, "*.txt"))
        {
            try
            {
                var file = ResolveWithin(instanceRoot, candidate);
                var info = new FileInfo(file);
                var length = info.Length;
                var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                var (description, time, version, cause, topFrame) = ReadCrashHeader(file);
                reports.Add(new MinecraftCrashReport(
                    Path.GetFileName(file),
                    description,
                    time,
                    version,
                    cause,
                    topFrame,
                    length,
                    modified));
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PathSafetyException)
            {
                // A report that vanished or resolves outside the instance is not part of its list.
            }
        }

        return reports
            .OrderByDescending(report => report.ModifiedUtc)
            .ThenBy(report => report.File, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Finds one crash report by file name, or null.</summary>
    public static MinecraftCrashReport? FindCrash(string instanceRoot, string file)
    {
        if (string.IsNullOrWhiteSpace(file))
            throw new ArgumentException("A crash report file name is required.", nameof(file));
        PathSafety.FileStem(file, 255);
        var directory = Path.Combine(instanceRoot, "crash-reports");
        var path = PathSafety.CombineWithin(directory, file);
        if (!File.Exists(path))
            return null;
        path = ResolveWithin(instanceRoot, path);
        var info = new FileInfo(path);
        var (description, time, version, cause, topFrame) = ReadCrashHeader(path);
        return new MinecraftCrashReport(
            Path.GetFileName(path),
            description,
            time,
            version,
            cause,
            topFrame,
            info.Length,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
    }

    /// <summary>Reads a bounded excerpt of a crash report for display, refusing a path outside the
    /// instance's own crash-reports directory and any link whose final target leaves the instance.</summary>
    public static string ReadCrashExcerpt(string instanceRoot, string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        PathSafety.FileStem(file, 255);
        var path = PathSafety.CombineWithin(
            Path.Combine(instanceRoot, "crash-reports"), file);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Crash report '{file}' does not exist.", path);
        path = ResolveWithin(instanceRoot, path);
        using var reader = new StreamReader(
            path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxCrashBytes];
        var read = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }

    /// <summary>Resolves every component below <paramref name="root"/> without following a link out
    /// of it. A link whose final target lies outside the instance is refused; a link that stays
    /// inside is followed to its target.</summary>
    internal static string ResolveWithin(string root, string path)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(path);
        if (!PathSafety.IsWithin(rootFull, full))
            throw new PathSafetyException($"'{path}' is outside '{rootFull}'.");
        var relative = Path.GetRelativePath(rootFull, full);
        if (relative is "." or "")
            return rootFull;

        var current = rootFull;
        foreach (var segment in relative.Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(candidate)
                ? new DirectoryInfo(candidate)
                : new FileInfo(candidate);
            if (info.LinkTarget is null)
            {
                current = candidate;
                continue;
            }

            var target = info.ResolveLinkTarget(returnFinalTarget: true)
                ?? throw new IOException($"'{candidate}' is a symbolic link that cannot be resolved.");
            var resolved = Path.GetFullPath(target.FullName);
            if (!PathSafety.IsWithin(rootFull, resolved))
                throw new PathSafetyException(
                    $"'{path}' resolves outside the instance root '{rootFull}'.");
            current = resolved;
        }

        return Path.GetFullPath(current);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string ResolveLog(string directory, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            PathSafety.FileStem(name, 255);
            return PathSafety.CombineWithin(directory, name);
        }

        var latest = Path.Combine(directory, "latest.log");
        if (File.Exists(latest))
            return latest;
        var newest = Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory)
                .Where(IsLogFile)
                .Select(file => (File: file, Written: TryLastWrite(file)))
                .Where(entry => entry.Written is not null)
                .OrderByDescending(entry => entry.Written)
                .Select(entry => entry.File)
                .FirstOrDefault()
            : null;
        return newest ?? latest;
    }

    private static DateTime? TryLastWrite(string file)
    {
        try
        {
            return File.GetLastWriteTimeUtc(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (string? Description, string? Time, string? Version, string? Cause, string? TopFrame)
        ReadCrashHeader(string path)
    {
        string text;
        try
        {
            using var reader = new StreamReader(
                path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[MaxCrashBytes];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            text = new string(buffer, 0, read);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, null, null, null, null);
        }

        var lines = text.Split('\n');
        string? description = null;
        var descriptionLines = new List<string>();
        string? time = null;
        string? version = null;
        string? cause = null;
        string? topFrame = null;
        var inDescription = false;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Description:", StringComparison.Ordinal))
            {
                inDescription = true;
                descriptionLines.Add(line["Description:".Length..].Trim());
                continue;
            }
            if (inDescription)
            {
                if (line.Length == 0 || line.StartsWith("--", StringComparison.Ordinal))
                    inDescription = false;
                else
                    descriptionLines.Add(line.Trim());
            }
            if (time is null && line.StartsWith("Time:", StringComparison.Ordinal))
                time = line["Time:".Length..].Trim();
            if (version is null && line.StartsWith("Minecraft Version:", StringComparison.Ordinal))
                version = line["Minecraft Version:".Length..].Trim();
            if (cause is null && ExceptionLine().IsMatch(line))
                cause = line.Trim();
            if (cause is not null && topFrame is null && line.TrimStart().StartsWith("at ", StringComparison.Ordinal))
                topFrame = line.Trim();
        }

        description = descriptionLines.Count == 0
            ? null
            : string.Join(' ', descriptionLines);
        return (description, time, version, cause, topFrame);
    }

    [GeneratedRegex(
        @"^\s*(?:[A-Za-z_$][A-Za-z0-9_.$]*(?:Exception|Error)(?::|$)|Caused by:)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionLine();
}
