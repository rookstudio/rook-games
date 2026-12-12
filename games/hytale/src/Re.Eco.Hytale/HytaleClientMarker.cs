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
    /// <summary>The numeric official build id this tree was produced from, when the source
    /// published one. It is the only value the official patch endpoint accepts as a start.</summary>
    public int? Build { get; init; }

    /// <summary>The build a started update is moving to. A non-null value means the last update
    /// did not finish; <see cref="Build"/> is the last step that completed.</summary>
    public int? PendingBuild { get; init; }

    /// <summary>The display label of <see cref="PendingBuild"/>, when known.</summary>
    public string? PendingVersion { get; init; }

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
        var files = await FileBaseline.RecordAsync(
            gameDirectory,
            new BaselineOptions
            {
                MaxHashedFileBytes = MaxHashedFileBytes,
                MaxHashedTotalBytes = MaxHashedTotalBytes,
                MaxFiles = int.MaxValue,
            },
            ct).ConfigureAwait(false);
        return [.. files.Select(file => new HytaleClientBaselineFile(
            file.Path,
            file.Bytes,
            file.Sha256,
            file.Hashed))];
    }

    /// <summary>Builds one marker over a freshly promoted client tree.</summary>
    public static Task<HytaleClientMarker> CreateAsync(
        string gameDirectory,
        string version,
        string patchline,
        string? sha256,
        string source,
        CancellationToken ct = default) =>
        CreateAsync(gameDirectory, version, patchline, sha256, source, build: null, ct);

    /// <summary>Builds one marker with the numeric build the source published.</summary>
    public static async Task<HytaleClientMarker> CreateAsync(
        string gameDirectory,
        string version,
        string patchline,
        string? sha256,
        string source,
        int? build,
        CancellationToken ct = default) =>
        new(
            version,
            patchline,
            sha256,
            source,
            DateTimeOffset.UtcNow,
            await BaselineAsync(gameDirectory, ct).ConfigureAwait(false))
        {
            Build = build,
        };

    /// <summary>Compares a recorded marker baseline with the tree on disk. It reads only; a
    /// missing or mismatched file means the tree is not the build the marker describes.</summary>
    public static Task<BaselineComparison> CompareAsync(
        string gameDirectory,
        IReadOnlyList<HytaleClientBaselineFile> files,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentNullException.ThrowIfNull(files);
        return FileBaseline.CompareAsync(
            gameDirectory,
            [.. files.Select(file => new BaselineFile(
                file.Path, file.Bytes, file.Sha256, file.Hashed))],
            ct);
    }

    /// <summary>Marks an update that started but has not finished. The current build stays
    /// readable; a later apply resumes from it instead of guessing.</summary>
    public HytaleClientMarker WithPending(int targetBuild, string? targetVersion) =>
        this with
        {
            PendingBuild = targetBuild,
            PendingVersion = targetVersion,
        };

    /// <summary>Clears an interrupted marker after a successful update or an explicit reset.</summary>
    public HytaleClientMarker ClearPending() =>
        this with
        {
            PendingBuild = null,
            PendingVersion = null,
        };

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

            var build = Number(root, "build");
            var pendingBuild = Number(root, "pendingBuild");
            var pendingProperty = Property(root, "pendingBuild");
            if (pendingProperty is { ValueKind: not JsonValueKind.Null }
                && pendingBuild is not (> 0 and <= int.MaxValue))
            {
                // A corrupt pending state must not look like a clean tree.
                return null;
            }

            return new HytaleClientMarker(
                version,
                patchline,
                Text(root, "sha256"),
                source,
                installedAt,
                files)
            {
                Build = build is > 0 and <= int.MaxValue ? (int)build.Value : null,
                PendingBuild = pendingBuild is > 0 and <= int.MaxValue
                    ? (int)pendingBuild.Value
                    : null,
                PendingVersion = Text(root, "pendingVersion"),
            };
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
        return value.TryGetInt64(out var number) ? number : null;
    }

    private static JsonElement? Property(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value;
        }

        return null;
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
