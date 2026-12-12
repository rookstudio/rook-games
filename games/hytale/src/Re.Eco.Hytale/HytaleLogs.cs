using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One local Hytale log or crash file: its stable surface id, the directory that decides
/// its kind, and the metadata a list needs without opening it.</summary>
public sealed record HytaleLogSource(
    string Id,
    string Kind,
    string Path,
    long Bytes,
    DateTimeOffset LastWrite);

/// <summary>One redacted log line and the severity its prefix declares.</summary>
public sealed record HytaleLogEntry(string Text, string Level);

/// <summary>How many matching lines carried one severity before paging.</summary>
public sealed record HytaleLogLevelCount(string Level, int Count);

/// <summary>A bounded tail of one Hytale log with session material redacted. `Truncated` means the
/// returned window or a line was shortened, never that the requested line count was smaller than
/// the file.</summary>
public sealed record HytaleLogTail(
    string SourceId,
    string Kind,
    string Path,
    IReadOnlyList<HytaleLogEntry> Entries,
    IReadOnlyList<HytaleLogLevelCount> Levels,
    bool Truncated,
    string? Warning,
    int TotalLines = 0,
    int StartLine = 0,
    long NextCursor = 0,
    bool Reset = false);

/// <summary>Finds and tails Hytale's own logs without a launcher console: the game log under
/// `UserData/Logs`, crash reports under `UserData/CrashReports` and `UserData/Crashes`, and the JVM
/// crash files the client writes beside its executable. It skips links, never writes and never
/// starts the game.</summary>
public sealed class HytaleLogs(HytaleGame game)
{
    /// <summary>The stable kind token for `UserData/Logs`.</summary>
    public const string GameKind = "game";

    /// <summary>The stable kind token for the two crash-report directories.</summary>
    public const string CrashKind = "crash";

    /// <summary>The stable kind token for `hs_err_pid*.log` and `replay_pid*.log`.</summary>
    public const string SystemKind = "system";

    private const int MaximumSources = 64;
    private const int MaximumCandidatesPerDirectory = 256;
    private const int MaximumTailBytes = 256 * 1024;
    private const int MaximumTailLines = 2000;
    private const int MaximumLineCharacters = 4000;
    private const string ListCommand = "rl hytale logs list";

    private static readonly string[] UserDataLogPatterns = ["*.log", "*.txt"];
    private static readonly string[] SystemLogPatterns = ["hs_err_pid*.log", "replay_pid*.log"];

    /// <summary>Lists the log and crash files an instance can produce, newest first. At most 64
    /// sources are returned; links and files outside the instance's own roots are omitted.</summary>
    public async Task<IReadOnlyList<HytaleLogSource>> ListAsync(
        string? instanceReference,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        return List(instance, ct);
    }

    /// <summary>Lists an already-resolved instance without reading durable state again.</summary>
    public IReadOnlyList<HytaleLogSource> List(
        HytaleInstance instance,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Describe(instance, ct);
    }

    /// <summary>Tails one source, the newest one when no id is given. The read is capped at the
    /// last 256 KiB, lines are clamped to 1..2000 and every returned line is at most 4000
    /// characters. Missing, unsafe or ambiguous ids fail with the listing command.</summary>
    public async Task<HytaleLogTail> TailAsync(
        string? instanceReference,
        string? sourceId,
        int lines,
        string? filter = null,
        int skip = 0,
        string? level = null,
        long? cursor = null,
        CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var sources = Describe(instance, ct);
        var source = ResolveSource(instance, sources, sourceId);
        return await ReadTailAsync(source, lines, filter, skip, level, cursor, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Follows one source and yields each non-empty batch of newly appended lines. With
    /// no source id it follows the newest source and switches when a newer file appears, yielding
    /// one empty batch with <see cref="HytaleLogTail.Reset"/> for the switch. With no cursor it
    /// starts at the current end, so replaying old output stays an explicit
    /// <see cref="TailAsync"/> read. Redaction, line caps and level filtering are the same as a
    /// bounded tail; the caller persists <see cref="HytaleLogTail.NextCursor"/> or keeps the
    /// enumerator alive.</summary>
    public async IAsyncEnumerable<HytaleLogTail> FollowAsync(
        string? instanceReference,
        string? sourceId,
        string? filter = null,
        string? level = null,
        long? cursor = null,
        TimeSpan? interval = null,
        int lines = MaximumTailLines,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var instance = await game.ResolveInstanceAsync(instanceReference, ct).ConfigureAwait(false);
        var sources = Describe(instance, ct);
        var source = ResolveSource(instance, sources, sourceId);
        var explicitSource = !string.IsNullOrWhiteSpace(sourceId);
        var offset = cursor ?? new FileInfo(source.Path).Length;
        var poll = interval ?? TimeSpan.FromSeconds(1);
        if (poll <= TimeSpan.Zero)
            throw new HytaleException("A log follow interval must be positive.");

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (!explicitSource)
            {
                var newest = Describe(instance, ct).FirstOrDefault();
                if (newest is not null
                    && !string.Equals(newest.Path, source.Path, PathComparison))
                {
                    source = newest;
                    offset = 0;
                    yield return new HytaleLogTail(
                        source.Id,
                        source.Kind,
                        source.Path,
                        [],
                        [],
                        false,
                        "A newer log source appeared; following it from the beginning.",
                        0,
                        0,
                        0,
                        true);
                }
            }

            var tail = await ReadTailAsync(
                source, lines, filter, 0, level, offset, ct).ConfigureAwait(false);
            offset = tail.NextCursor;
            if (tail.Entries.Count > 0)
                yield return tail;
            await Task.Delay(poll, ct).ConfigureAwait(false);
        }
    }

    private static HytaleLogSource ResolveSource(
        HytaleInstance instance,
        IReadOnlyList<HytaleLogSource> sources,
        string? sourceId)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            if (sources.Count == 0)
            {
                throw new HytaleException(
                    $"Hytale instance '{instance.Name}' has no logs or crash reports yet. "
                    + $"Run: {ListCommand} after playing once.");
            }

            return sources[0];
        }

        var id = sourceId.Trim();
        if (id is "." or ".."
            || id.IndexOfAny([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]) >= 0)
        {
            throw new HytaleException(
                $"'{sourceId}' is not a Hytale log source id and is never used as a path. "
                + $"Run: {ListCommand}");
        }

        var matches = sources
            .Where(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (matches.Length == 1)
            return matches[0];
        if (matches.Length > 1)
        {
            throw new HytaleException(
                $"Hytale log source '{id}' is ambiguous; use one of: "
                + $"{string.Join(", ", matches.Select(item => item.Id))}. Run: {ListCommand}");
        }

        throw new HytaleException(
            $"No Hytale log source '{id}' for instance '{instance.Name}'. Run: {ListCommand}");
    }

    private static IReadOnlyList<HytaleLogSource> Describe(
        HytaleInstance instance,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var userData = instance.UserDataDirectory;
        var candidates = new List<Candidate>();
        AddGroup(candidates, Path.Combine(userData, "Logs"), GameKind, UserDataLogPatterns, ct);
        AddGroup(
            candidates,
            Path.Combine(userData, "CrashReports"),
            CrashKind,
            UserDataLogPatterns,
            ct);
        AddGroup(candidates, Path.Combine(userData, "Crashes"), CrashKind, UserDataLogPatterns, ct);
        AddGroup(
            candidates,
            instance.GameDirectory,
            SystemKind,
            SystemLogPatterns,
            ct);

        // Ids are derived before the newest-first sort so a file keeps the same id even when its
        // timestamp changes. Kind then full path is a stable tie-break for duplicate file names.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var sources = new List<HytaleLogSource>(candidates.Count);
        foreach (var candidate in candidates
            .OrderBy(item => item.Kind, StringComparer.Ordinal)
            .ThenBy(item => item.Path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(candidate.Path);
            var baseId = $"{candidate.Kind}-{fileName}";
            var id = baseId;
            if (ids.TryGetValue(baseId, out var seen))
            {
                seen++;
                ids[baseId] = seen;
                id = $"{baseId}-{seen}";
            }
            else
            {
                ids[baseId] = 1;
            }

            sources.Add(new HytaleLogSource(
                id, candidate.Kind, candidate.Path, candidate.Bytes, candidate.LastWrite));
        }

        return sources
            .OrderByDescending(item => item.LastWrite)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .Take(MaximumSources)
            .ToArray();
    }

    private static void AddGroup(
        List<Candidate> into,
        string directory,
        string kind,
        IReadOnlyList<string> patterns,
        CancellationToken ct)
    {
        foreach (var path in Files(directory, patterns, ct))
            AddCandidate(into, path, kind, directory, ct);
    }

    /// <summary>Direct child files only. A linked directory or file is skipped both by the
    /// enumeration options and by the explicit attribute checks.</summary>
    private static IReadOnlyList<string> Files(
        string directory,
        IReadOnlyList<string> patterns,
        CancellationToken ct)
    {
        var result = new List<string>();
        if (!Directory.Exists(directory))
            return result;

        try
        {
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return result;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return result;
        }

        var seen = new HashSet<string>(PathComparer);
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var pattern in patterns)
            {
                var count = 0;
                foreach (var path in Directory.EnumerateFiles(directory, pattern, options))
                {
                    ct.ThrowIfCancellationRequested();
                    if (++count > MaximumCandidatesPerDirectory)
                        break;
                    if (seen.Add(Path.GetFullPath(path)))
                        result.Add(path);
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            // A directory that becomes unreadable halfway through keeps the files already read.
        }

        return result;
    }

    private static void AddCandidate(
        List<Candidate> into,
        string path,
        string kind,
        string root,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var full = Path.GetFullPath(path);
            if (!IsUnder(full, root))
                return;
            var attributes = File.GetAttributes(full);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return;
            var info = new FileInfo(full);
            if (!info.Exists)
                return;
            into.Add(new Candidate(
                kind, full, info.Length, new DateTimeOffset(info.LastWriteTimeUtc)));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or SecurityException)
        {
            // An unreadable or vanished file is omitted instead of failing the whole list.
        }
    }

    private static bool IsUnder(string path, string root)
    {
        var rootPath = Path.GetFullPath(root);
        var prefix = rootPath.EndsWith(Path.DirectorySeparatorChar)
            ? rootPath
            : rootPath + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, PathComparison);
    }

    private static async Task<HytaleLogTail> ReadTailAsync(
        HytaleLogSource source,
        int lines,
        string? filter,
        int skip,
        string? level,
        long? cursor,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        LogLevel? minimum = null;
        if (!string.IsNullOrWhiteSpace(level))
        {
            if (!LogLevelParser.TryParse(level, out var parsed))
            {
                throw new HytaleException(
                    $"Unknown Hytale log level '{level}'. Use trace, debug, info, warn, error "
                    + "or fatal.");
            }

            minimum = parsed;
        }

        LogTail tail;
        try
        {
            var options = new LogTailOptions
            {
                Lines = Math.Clamp(lines, 1, MaximumTailLines),
                MaxBytes = MaximumTailBytes,
                MaxLineCharacters = MaximumLineCharacters,
                Filter = filter,
                Skip = Math.Clamp(skip, 0, MaximumTailLines * 100),
                MinimumLevel = minimum,
            };
            tail = cursor is { } offset
                ? await LogTailReader.ReadSinceAsync(
                    source.Path, new LogCursor(offset), options, ct).ConfigureAwait(false)
                : await LogTailReader.ReadAsync(source.Path, options, ct).ConfigureAwait(false);
        }
        catch (LogTailException exception)
        {
            throw new HytaleException(
                $"{exception.Message} Run: {ListCommand}",
                exception);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException or SecurityException)
        {
            throw new HytaleException(
                $"Could not read Hytale log '{source.Path}'; it may have been removed or is not "
                + $"readable. Run: {ListCommand}",
                exception);
        }

        var returned = new List<HytaleLogEntry>(tail.Records.Count);
        var shortened = tail.ShortenedLines;
        foreach (var record in tail.Records)
        {
            ct.ThrowIfCancellationRequested();
            var redacted = LogRedactor.Redact(record.Text);
            if (redacted.Length > MaximumLineCharacters)
            {
                redacted = redacted[..(MaximumLineCharacters - 3)] + "...";
                shortened++;
            }

            returned.Add(new HytaleLogEntry(
                redacted,
                record.Level.ToString().ToLowerInvariant()));
        }

        var levels = tail.LevelCounts
            .OrderByDescending(pair => pair.Key)
            .Select(pair => new HytaleLogLevelCount(
                pair.Key.ToString().ToLowerInvariant(),
                pair.Value))
            .ToArray();

        var warnings = new List<string>();
        if (tail.Windowed)
        {
            warnings.Add(
                "Read the last "
                + (MaximumTailBytes / 1024).ToString(CultureInfo.InvariantCulture)
                + " KiB of "
                + tail.FileBytes.ToString(CultureInfo.InvariantCulture)
                + " bytes; older output is omitted.");
        }

        if (shortened > 0)
        {
            warnings.Add(
                shortened.ToString(CultureInfo.InvariantCulture)
                + " line(s) were shortened to "
                + MaximumLineCharacters.ToString(CultureInfo.InvariantCulture)
                + " characters.");
        }

        return new HytaleLogTail(
            source.Id,
            source.Kind,
            source.Path,
            returned,
            levels,
            tail.Windowed || shortened > 0,
            warnings.Count == 0 ? null : string.Join(' ', warnings),
            tail.TotalLines,
            tail.StartLine,
            tail.NextOffset,
            tail.Reset);
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private sealed record Candidate(
        string Kind,
        string Path,
        long Bytes,
        DateTimeOffset LastWrite);
}
