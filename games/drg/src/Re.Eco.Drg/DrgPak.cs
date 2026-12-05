using Re.GameKit;
using UAssetAPI;

namespace Re.Eco.Drg;

/// <summary>A pak cannot be read as a DRG mod, or one of its paths is outside the game tree.</summary>
public sealed class DrgPakException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>One open DRG pak. The reader owns a file stream and exposes raw entry names, exactly as
/// stored in the index; callers use <see cref="Normalize"/> before comparing paths.</summary>
public sealed class DrgPak : IDisposable
{
    private readonly FileStream _stream;
    private readonly PakReader _reader;
    private bool _disposed;

    private DrgPak(FileStream stream, PakReader reader, string path)
    {
        _stream = stream;
        _reader = reader;
        Path = path;
        MountPoint = reader.GetMountPoint();
        Version = reader.GetVersion();
    }

    /// <summary>The pak file path.</summary>
    public string Path { get; }

    /// <summary>The mount point stored in the index.</summary>
    public string MountPoint { get; }

    /// <summary>The pak version stored in the footer.</summary>
    public PakVersion Version { get; }

    /// <summary>Opens a pak without extracting its index to disk.</summary>
    public static DrgPak Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        DrgNative.Ensure();
        FileStream? stream = null;
        try
        {
            stream = File.OpenRead(path);
            var reader = new PakBuilder().Reader(stream);
            return new DrgPak(stream, reader, System.IO.Path.GetFullPath(path));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            stream?.Dispose();
            throw new DrgPakException($"'{path}' is not a readable Unreal pak: {exception.Message}",
                exception);
        }
    }

    /// <summary>Raw entry names in the pak index.</summary>
    public IReadOnlyList<string> Files() => _reader.Files();

    /// <summary>Reads one raw entry, or null when it is absent.</summary>
    public byte[]? Read(string rawPath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawPath);
        try
        {
            return _reader.Get(_stream, rawPath);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new DrgPakException(
                $"Cannot read '{rawPath}' from '{Path}': {exception.Message}", exception);
        }
    }

    /// <summary>Resolves one raw entry through the mount point and strips the <c>../../../</c>
    /// prefix, so the result is a path relative to the game root (<c>FSD/...</c>).</summary>
    public string Normalize(string rawPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawPath);
        var mount = MountPoint.Replace('\\', '/').TrimEnd('/');
        var raw = rawPath.Replace('\\', '/').TrimStart('/');
        var joined = mount.Length == 0 ? raw : mount + "/" + raw;
        const string parent = "../../../";
        var index = joined.IndexOf(parent, StringComparison.Ordinal);
        if (index >= 0)
            joined = joined[(index + parent.Length)..];
        joined = joined.TrimStart('/');
        if (joined.Length == 0
            || joined.Contains("../", StringComparison.Ordinal)
            || joined.Contains("/..", StringComparison.Ordinal))
        {
            throw new DrgPakException(
                $"Pak entry '{rawPath}' escapes the game root (mount '{MountPoint}').");
        }
        if (!joined.StartsWith("FSD/", StringComparison.OrdinalIgnoreCase)
            && !joined.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase))
        {
            throw new DrgPakException(
                $"Pak entry '{rawPath}' is outside FSD/Engine (resolved '{joined}').");
        }
        return joined;
    }

    /// <summary>Maps a normalized pak path to the UE package path.</summary>
    public static string GamePath(string normalized)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalized);
        var path = normalized.Replace('\\', '/');
        var dot = path.LastIndexOf('.');
        if (dot > path.LastIndexOf('/'))
            path = path[..dot];
        if (path.StartsWith("FSD/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Game/" + path["FSD/Content/".Length..];
        if (path.StartsWith("Engine/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Engine/" + path["Engine/Content/".Length..];
        var plugins = path.IndexOf("/Plugins/", StringComparison.OrdinalIgnoreCase);
        if (plugins >= 0)
        {
            var after = path[(plugins + "/Plugins/".Length)..];
            var content = after.IndexOf("/Content/", StringComparison.OrdinalIgnoreCase);
            if (content > 0)
                return "/" + after[..content] + after[(content + "/Content".Length)..];
        }
        throw new DrgPakException($"'{normalized}' is not a game content path.");
    }

    /// <summary>Inspects a pak without keeping it open.</summary>
    public static DrgPakInfo Inspect(string path, string? sha256 = null)
    {
        try
        {
            var hash = sha256 ?? AtomicFile.Sha256File(path);
            var size = new FileInfo(path).Length;
            using var pak = Open(path);
            var files = pak.Files();
            var spacerig = new List<string>();
            var cave = new List<string>();
            var warnings = new List<string>();
            foreach (var raw in files)
            {
                string normalized;
                try
                {
                    normalized = pak.Normalize(raw);
                }
                catch (DrgPakException exception)
                {
                    warnings.Add(exception.Message);
                    continue;
                }
                var name = System.IO.Path.GetFileName(normalized);
                if (name.Equals("InitSpacerig.uasset", StringComparison.OrdinalIgnoreCase))
                    spacerig.Add(normalized);
                else if (name.Equals("InitCave.uasset", StringComparison.OrdinalIgnoreCase))
                    cave.Add(normalized);
            }
            return new DrgPakInfo(
                hash,
                size,
                pak.Version.ToString(),
                pak.MountPoint,
                files,
                spacerig,
                cave,
                files.Any(file => System.IO.Path.GetFileName(file)
                    .Equals("AssetRegistry.bin", StringComparison.OrdinalIgnoreCase)),
                warnings);
        }
        catch (DrgPakException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            throw new DrgPakException(
                $"'{path}' changed or disappeared while it was inspected: {exception.Message}",
                exception);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _reader.Dispose();
        _stream.Dispose();
    }
}
