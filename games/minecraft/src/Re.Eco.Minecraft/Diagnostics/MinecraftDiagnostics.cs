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
    /// log. Gzip archives are decompressed under a byte budget, and an uncompressed log is read from
    /// a tail window; only <see cref="MaxLogLineChars"/> characters are kept per line. The result is
    /// marked truncated whenever the window or a cap stopped the read.</summary>
    public static async Task<MinecraftLogTail> ReadLogAsync(
        string instanceRoot,
        string? name,
        int lines,
        string? grep = null,
        string? level = null,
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

        await using var physical = new FileStream(
            file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        GZipStream? gzip = null;
        var windowed = false;
        try
        {
            Stream payload = physical;
            if (file.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            {
                gzip = new GZipStream(physical, CompressionMode.Decompress, leaveOpen: true);
                payload = gzip;
            }
            else
            {
                windowed = SeekPlainTail(physical);
            }

            var budget = new BudgetStream(payload, MaxLogBytes);
            var tail = await ReadTailAsync(budget, lines, ct).ConfigureAwait(false);
            var filtered = Filter(tail.Lines, grep, level);
            return new MinecraftLogTail(
                Path.GetFileName(file),
                filtered.Count,
                Truncated: windowed || budget.Exhausted || tail.Total > tail.Lines.Count || tail.Capped,
                string.Join('\n', filtered));
        }
        finally
        {
            gzip?.Dispose();
        }
    }

    /// <summary>Applies the optional substring and level filters to an already bounded tail. A
    /// filter never widens the read: it selects from the same bytes the unfiltered command would
    /// show, so a multi-gigabyte log is never rescanned to find an older match.</summary>
    private static IReadOnlyList<string> Filter(
        IEnumerable<string> lines, string? grep, string? level)
    {
        IEnumerable<string> selected = lines;
        if (!string.IsNullOrWhiteSpace(grep))
            selected = selected.Where(line => line.Contains(grep, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(level))
        {
            var wanted = level.Trim();
            selected = selected.Where(line =>
                string.Equals(LogLevel(line), wanted, StringComparison.OrdinalIgnoreCase));
        }
        return selected.ToArray();
    }

    private static string? LogLevel(string line)
    {
        // Minecraft's console layout is [HH:mm:ss] [thread/LEVEL]: ...; a continuation line has no
        // level and therefore cannot match a level filter.
        var close = line.IndexOf("]:", StringComparison.Ordinal);
        if (close < 0)
            return null;
        var slash = line.LastIndexOf('/', close);
        if (slash < 0)
            return null;
        var start = slash + 1;
        return start >= close ? null : line[start..close];
    }

    /// <summary>Reads the trailing lines of one plain text file inside the instance, using the same
    /// tail window, byte budget and line cap as a log read. It is used for a JVM fatal-error file so
    /// <c>doctor</c> cannot pull an unbounded file into its report.</summary>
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
        await using var physical = new FileStream(
            file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        SeekPlainTail(physical);
        var budget = new BudgetStream(physical, MaxLogBytes);
        var tail = await ReadTailAsync(budget, lines, ct).ConfigureAwait(false);
        return string.Join('\n', tail.Lines);
    }

    /// <summary>Moves an uncompressed log cursor to the start of its tail window and returns true
    /// when earlier bytes were skipped. A partial first line is discarded so the result starts on a
    /// line boundary.</summary>
    private static bool SeekPlainTail(FileStream stream)
    {
        if (stream.Length <= MaxPlainTailBytes)
            return false;
        stream.Seek(stream.Length - MaxPlainTailBytes, SeekOrigin.Begin);
        var value = stream.ReadByte();
        while (value >= 0 && value != '\n')
            value = stream.ReadByte();
        return true;
    }

    private static async Task<(Queue<string> Lines, int Total, bool Capped)> ReadTailAsync(
        Stream payload,
        int lines,
        CancellationToken ct)
    {
        var ring = new Queue<string>(lines);
        var total = 0;
        var capped = false;
        var line = new StringBuilder();
        var lineOverCap = false;
        var buffer = new char[8192];
        using var reader = new StreamReader(
            payload, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            var span = buffer.AsSpan(0, read);
            while (!span.IsEmpty)
            {
                var newline = span.IndexOf('\n');
                var chunk = newline < 0 ? span : span[..newline];
                Append(chunk);
                if (newline < 0)
                    break;
                Emit();
                span = span[(newline + 1)..];
            }
        }
        if (line.Length > 0 || lineOverCap)
            Emit();
        return (ring, total, capped);

        void Append(ReadOnlySpan<char> chunk)
        {
            if (lineOverCap || chunk.IsEmpty)
                return;
            var room = MaxLogLineChars - line.Length;
            if (chunk.Length > room)
            {
                line.Append(chunk[..room]);
                lineOverCap = true;
                return;
            }
            line.Append(chunk);
        }

        void Emit()
        {
            if (!lineOverCap && line.Length > 0 && line[^1] == '\r')
                line.Length--;
            capped |= lineOverCap;
            ring.Enqueue(line.ToString());
            total++;
            if (ring.Count > lines)
                ring.Dequeue();
            line.Clear();
            lineOverCap = false;
        }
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

    /// <summary>A read-only pass-through that stops after a fixed number of bytes. Exhaustion is
    /// sticky and visible to the caller, which reports the read as truncated rather than pretending
    /// the file ended.</summary>
    private sealed class BudgetStream(Stream inner, long budget) : Stream
    {
        private long _remaining = budget;

        public bool Exhausted { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining <= 0)
            {
                Exhausted = true;
                return 0;
            }
            var allowed = (int)Math.Min(buffer.Length, _remaining);
            var read = inner.Read(buffer[..allowed]);
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_remaining <= 0)
            {
                Exhausted = true;
                return 0;
            }
            var allowed = (int)Math.Min(buffer.Length, _remaining);
            var read = await inner.ReadAsync(buffer[..allowed], ct).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }

    [GeneratedRegex(
        @"^\s*(?:[A-Za-z_$][A-Za-z0-9_.$]*(?:Exception|Error)(?::|$)|Caused by:)",
        RegexOptions.CultureInvariant)]
    private static partial Regex ExceptionLine();
}
