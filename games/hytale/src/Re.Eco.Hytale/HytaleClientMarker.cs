using System.Globalization;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One file the launcher recorded from an installed client tree. A path is relative to
/// the client root with forward slashes. <see cref="Hashed"/> says whether <see cref="Sha256"/> is
/// authoritative; files over the hash limits keep only their size.</summary>
public sealed record HytaleClientBaselineFile(
    string Path,
    long Bytes,
    string? Sha256,
    bool Hashed);

/// <summary>The launcher-owned record of one installed client build. It lives beside the official
/// `latest` tree, so a promote swap replaces the client without deleting the record. It is not the
/// official manifest: the version, digest and source are whatever produced this tree.</summary>
public sealed record HytaleClientMarker(
    string Version,
    string Patchline,
    string? Sha256,
    string Source,
    DateTimeOffset InstalledAt,
    IReadOnlyList<HytaleClientBaselineFile> Files)
{
    /// <summary>The marker's file name under `install/&lt;patchline&gt;/package/game`.</summary>
    public const string FileName = "rook-client.json";

    /// <summary>Per-file hash limit; larger files keep only their size.</summary>
    public const long MaxHashedFileBytes = 8L * 1024 * 1024;

    /// <summary>Total hashed-data budget for one baseline.</summary>
    public const long MaxHashedTotalBytes = 512L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>The marker path for one client tree, a sibling of the tree itself.</summary>
    public static string PathFor(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        var parent = Path.GetDirectoryName(full)
            ?? throw new ArgumentException(
                $"'{gameDirectory}' has no parent directory.", nameof(gameDirectory));
        return Path.Combine(parent, FileName);
    }

    /// <summary>Marks a bounded baseline: every file's relative path and size, plus SHA-256 for
    /// small files within the hash budget. Unreadable entries keep their size and no digest.</summary>
    public static async Task<IReadOnlyList<HytaleClientBaselineFile>> BaselineAsync(
        string gameDirectory,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
        if (!Directory.Exists(root))
            return [];

        var files = new List<HytaleClientBaselineFile>();
        long hashedBytes = 0;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (!PathSafety.TryRelative(relative, out var safe))
                continue;

            long bytes;
            try
            {
                bytes = new FileInfo(file).Length;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            string? sha256 = null;
            var hashed = false;
            if (bytes <= MaxHashedFileBytes && hashedBytes + bytes <= MaxHashedTotalBytes)
            {
                try
                {
                    sha256 = await AtomicFile.Sha256Async(file, ct).ConfigureAwait(false);
                    hashed = true;
                    hashedBytes += bytes;
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    // The size is still evidence; the digest remains unknown.
                }
            }

            files.Add(new HytaleClientBaselineFile(safe, bytes, sha256, hashed));
        }

        return files;
    }

    /// <summary>Builds one marker over a freshly promoted client tree.</summary>
    public static async Task<HytaleClientMarker> CreateAsync(
        string gameDirectory,
        string version,
        string patchline,
        string? sha256,
        string source,
        CancellationToken ct = default) =>
        new(
            version,
            patchline,
            sha256,
            source,
            DateTimeOffset.UtcNow,
            await BaselineAsync(gameDirectory, ct).ConfigureAwait(false));

    /// <summary>Writes one marker atomically through the kit's replace-on-rename path.</summary>
    public static Task WriteAsync(
        string path,
        HytaleClientMarker marker,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(marker);
        return AtomicFile.WriteJsonAsync(path, marker, Options, ct: ct);
    }

    /// <summary>Reads the marker for one client tree. A missing, unreadable or unparseable marker
    /// is "version unknown": this never throws.</summary>
    public static HytaleClientMarker? TryReadFor(string gameDirectory)
    {
        try
        {
            return TryRead(PathFor(gameDirectory));
        }
        catch (Exception exception) when (exception is ArgumentException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>Reads one marker path tolerantly. A malformed record is treated as absent.</summary>
    public static HytaleClientMarker? TryRead(string markerPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markerPath);
        if (!File.Exists(markerPath))
            return null;
        try
        {
            using var stream = File.OpenRead(markerPath);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            var version = Text(root, "version");
            var patchline = Text(root, "patchline");
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(patchline))
                return null;
            var source = Text(root, "source") ?? "unknown";
            var installedAt = Date(root, "installedAt") ?? DateTimeOffset.MinValue;
            if (!root.TryGetProperty("files", out var filesElement)
                || filesElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            var files = new List<HytaleClientBaselineFile>();
            foreach (var item in filesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return null;
                var relative = Text(item, "path");
                if (string.IsNullOrWhiteSpace(relative)
                    || !PathSafety.TryRelative(relative, out var safe))
                {
                    return null;
                }
                var bytes = Number(item, "bytes");
                if (bytes is null or < 0)
                    return null;
                var digest = Text(item, "sha256");
                var hashed = Bool(item, "hashed") && digest is not null;
                files.Add(new HytaleClientBaselineFile(
                    safe,
                    bytes.Value,
                    hashed ? digest : null,
                    hashed));
            }

            return new HytaleClientMarker(
                version,
                patchline,
                Text(root, "sha256"),
                source,
                installedAt,
                files);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or NotSupportedException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }
        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static long? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }
        if (value.TryGetInt64(out var number))
            return number;
        return value.TryGetDouble(out var real)
            ? (long)real
            : null;
    }

    private static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
        && (value.ValueKind == JsonValueKind.True
            || (value.ValueKind == JsonValueKind.String
                && bool.TryParse(value.GetString(), out var parsed)
                && parsed));

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        DateTimeOffset.TryParse(
            Text(element, name),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var value)
            ? value
            : null;
}
