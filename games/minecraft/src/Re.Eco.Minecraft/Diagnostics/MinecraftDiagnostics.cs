using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Re.GameKit;

namespace Re.Eco.Minecraft.Diagnostics;

/// <summary>One file under an instance's <c>logs</c> directory.</summary>
internal sealed record MinecraftLogFile(string Name, long SizeBytes, DateTimeOffset ModifiedUtc);

/// <summary>The requested tail of one log file. A file with more lines than requested is marked
/// truncated so a surface can say "showing the last N lines" without lying about the whole file.</summary>
internal sealed record MinecraftLogTail(string Name, int Lines, bool Truncated, string Content);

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

    /// <summary>Lists log files, newest first. The directory may be absent, which is not an error.</summary>
    public static IReadOnlyList<MinecraftLogFile> ListLogs(string instanceRoot)
    {
        var directory = Path.Combine(instanceRoot, "logs");
        if (!Directory.Exists(directory))
            return [];
        return Directory.EnumerateFiles(directory)
            .Where(file => file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase))
            .Select(file => new MinecraftLogFile(
                Path.GetFileName(file),
                new FileInfo(file).Length,
                new DateTimeOffset(File.GetLastWriteTimeUtc(file), TimeSpan.Zero)))
            .OrderByDescending(file => file.ModifiedUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads the last <paramref name="lines"/> lines of one log, defaulting to the newest
    /// log. Gzip archives are decompressed on the fly. The result is capped so a terminal command
    /// cannot accidentally stream a multi-gigabyte log.</summary>
    public static async Task<MinecraftLogTail> ReadLogAsync(
        string instanceRoot,
        string? name,
        int lines,
        CancellationToken ct = default)
    {
        if (lines <= 0 || lines > MaxLogTailLines)
            throw new ArgumentOutOfRangeException(
                nameof(lines), $"A log tail must be between 1 and {MaxLogTailLines} lines.");
        var directory = Path.Combine(instanceRoot, "logs");
        var file = ResolveLog(directory, name);
        if (!File.Exists(file))
            throw new FileNotFoundException($"Log '{name ?? "latest.log"}' does not exist.", file);

        await using var physical = new FileStream(
            file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Stream payload = physical;
        GZipStream? gzip = null;
        try
        {
            if (file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                gzip = new GZipStream(physical, CompressionMode.Decompress, leaveOpen: true);
                payload = gzip;
            }

            using var reader = new StreamReader(
                payload, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            var ring = new Queue<string>(lines);
            var total = 0;
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                ring.Enqueue(line);
                total++;
                if (ring.Count > lines)
                    ring.Dequeue();
            }

            return new MinecraftLogTail(
                Path.GetFileName(file),
                ring.Count,
                Truncated: total > ring.Count,
                string.Join('\n', ring));
        }
        finally
        {
            gzip?.Dispose();
        }
    }

    /// <summary>Lists crash reports newest first, reading only their headers for the summary. The
    /// files themselves stay untouched.</summary>
    public static IReadOnlyList<MinecraftCrashReport> ListCrashes(string instanceRoot)
    {
        var directory = Path.Combine(instanceRoot, "crash-reports");
        if (!Directory.Exists(directory))
            return [];
        var reports = new List<MinecraftCrashReport>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.txt"))
        {
            var info = new FileInfo(file);
            var (description, time, version, cause, topFrame) = ReadCrashHeader(file);
            reports.Add(new MinecraftCrashReport(
                Path.GetFileName(file),
                description,
                time,
                version,
                cause,
                topFrame,
                info.Length,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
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
    /// instance's own crash-reports directory.</summary>
    public static string ReadCrashExcerpt(string instanceRoot, string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        PathSafety.FileStem(file, 255);
        var path = PathSafety.CombineWithin(
            Path.Combine(instanceRoot, "crash-reports"), file);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Crash report '{file}' does not exist.", path);
        using var reader = new StreamReader(
            path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[MaxCrashBytes];
        var read = reader.ReadBlock(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }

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
                .Where(file => file.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".log.gz", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault()
            : null;
        return newest ?? latest;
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
