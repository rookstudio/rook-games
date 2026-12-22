using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>A pak cannot be read as a DRG mod, or one of its paths is outside the game tree.</summary>
public sealed class DrgPakException(string message, Exception? inner = null, string? code = null)
    : Exception(message, inner)
{
    /// <summary>The stable codec refusal code when the failure came from the pak codec point.</summary>
    public string? Code { get; } = code;
}

/// <summary>The consumer-side pak codec seam used by the DRG product code. Production binds it to
/// the bounded <see cref="DrgPakCodecContract"/> point; tests may supply a small in-process
/// implementation.</summary>
public interface IDrgPakCodec
{
    /// <summary>Inspects one pak and writes the bounded listing under <paramref name="workDirectory"/>.</summary>
    Task<DrgPakListing> InspectAsync(
        string pakPath,
        string workDirectory,
        CancellationToken ct = default);

    /// <summary>Extracts selected entries into <paramref name="outputDirectory"/>.</summary>
    Task ExtractAsync(
        string pakPath,
        IReadOnlyList<DrgPakExtractEntry> entries,
        string outputDirectory,
        string workDirectory,
        CancellationToken ct = default);

    /// <summary>Packs one directory tree into a pak at <paramref name="outputPath"/>.</summary>
    Task<DrgPakPackResult> PackAsync(
        string inputDirectory,
        string outputPath,
        string mountPoint,
        CancellationToken ct = default);
}

/// <summary>Per-operation scratch directory under the launcher cache root. Every directory is
/// created through the confined helper and removed on dispose, with link refusal preserved.</summary>
internal sealed class DrgScratch : IDisposable
{
    private readonly string _launcherRoot;
    private readonly string _relative;

    private DrgScratch(string launcherRoot, string relative)
    {
        _launcherRoot = launcherRoot;
        _relative = relative;
        Root = Path.Combine(
            launcherRoot,
            relative.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>The absolute scratch directory path.</summary>
    public string Root { get; }

    /// <summary>Creates a fresh unique scratch tree under <c>cache/</c>.</summary>
    public static DrgScratch Create(DrgLayout layout, string prefix)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        DrgConfinement.EnsureDirectory(layout.LauncherRoot, "cache");
        var relative = "cache/" + prefix + "-" + Guid.NewGuid().ToString("n");
        DrgConfinement.EnsureDirectory(layout.LauncherRoot, relative);
        return new DrgScratch(layout.LauncherRoot, relative);
    }

    /// <summary>The launcher-root-relative form of one child below this scratch tree.</summary>
    public string Relative(string child)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(child);
        var normalized = child.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0
            || normalized.Split('/').Any(segment => segment is "" or "." or ".."))
        {
            throw new PathSafetyException($"'{child}' is not a safe scratch child path.");
        }
        return _relative + "/" + normalized;
    }

    /// <summary>Creates and returns one child directory below this scratch tree.</summary>
    public string EnsureDirectory(string child)
    {
        DrgConfinement.EnsureDirectory(_launcherRoot, Relative(child));
        return Path.Combine(
            Root,
            child.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Writes one confined file below this scratch tree.</summary>
    public void WriteFile(string child, ReadOnlySpan<byte> bytes) =>
        DrgConfinement.WriteFile(_launcherRoot, Relative(child), bytes);

    /// <summary>Best-effort deletes this scratch tree.</summary>
    public void Dispose() => DrgConfinement.TryDeleteDirectory(_launcherRoot, _relative);
}

/// <summary>Data and path helpers for DRG paks. Reading, extracting and writing pak containers
/// happens through the bounded pak codec point; this type never touches the native UAssetAPI pak
/// reader/writer.</summary>
public static class DrgPak
{
    /// <summary>True when a codec exception code is a point-level refusal that must stay typed
    /// instead of being folded into a malformed-pak finding.</summary>
    internal static bool IsCodecRefusal(string? code) => code is
        DrgPakCodecContract.UnavailableCode
        or DrgPakCodecContract.ConflictedCode
        or DrgPakCodecContract.DeniedCode
        or DrgPakCodecContract.MisconfiguredCode;

    /// <summary>Returns the codec or fails closed with the stable unavailable code. A missing
    /// codec is never replaced by an in-process native fallback.</summary>
    internal static IDrgPakCodec RequireCodec(IDrgPakCodec? codec) =>
        codec ?? throw new DrgPakException(
            "The DRG pak codec is unavailable.",
            code: DrgPakCodecContract.UnavailableCode);

    /// <summary>Resolves one raw entry through the mount point and strips the <c>../../../</c>
    /// prefix, so the result is a path relative to the game root (<c>FSD/...</c>).</summary>
    public static string Normalize(string rawPath, string mountPoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawPath);
        ArgumentNullException.ThrowIfNull(mountPoint);
        var mount = mountPoint.Replace('\\', '/').TrimEnd('/');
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
                $"Pak entry '{rawPath}' escapes the game root (mount '{mountPoint}').");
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

    /// <summary>Lists one pak through the codec using a caller-owned work directory.</summary>
    internal static async Task<DrgPakListing> ListInAsync(
        IDrgPakCodec codec,
        string path,
        string workDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(workDirectory);
        try
        {
            return await codec.InspectAsync(path, workDirectory, ct).ConfigureAwait(false);
        }
        catch (DrgPakException)
        {
            throw;
        }
        catch (DrgPakCodecException exception)
        {
            throw new DrgPakException(
                $"'{path}' is not a readable Unreal pak: {exception.Message}",
                exception,
                exception.Code);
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

    /// <summary>Lists one pak through the codec in a fresh cache scratch directory.</summary>
    public static async Task<DrgPakListing> ListAsync(
        IDrgPakCodec codec,
        DrgLayout layout,
        string path,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentNullException.ThrowIfNull(layout);
        using var scratch = DrgScratch.Create(layout, "inspect");
        return await ListInAsync(codec, path, scratch.Root, ct).ConfigureAwait(false);
    }

    /// <summary>Inspects a pak through the codec and derives the mod-summary fields without
    /// keeping the pak open.</summary>
    public static async Task<DrgPakInfo> InspectAsync(
        IDrgPakCodec codec,
        DrgLayout layout,
        string path,
        string? sha256 = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var resolved = RequireCodec(codec);
        using var scratch = DrgScratch.Create(layout, "inspect");
        var listing = await ListInAsync(resolved, path, scratch.Root, ct).ConfigureAwait(false);
        var files = listing.Files;
        var spacerig = new List<string>();
        var cave = new List<string>();
        var warnings = new List<string>();
        foreach (var raw in files)
        {
            string normalized;
            try
            {
                normalized = Normalize(raw, listing.MountPoint);
            }
            catch (DrgPakException exception)
            {
                warnings.Add(exception.Message);
                continue;
            }
            var name = Path.GetFileName(normalized);
            if (name.Equals("InitSpacerig.uasset", StringComparison.OrdinalIgnoreCase))
                spacerig.Add(normalized);
            else if (name.Equals("InitCave.uasset", StringComparison.OrdinalIgnoreCase))
                cave.Add(normalized);
        }
        return new DrgPakInfo(
            sha256 ?? listing.Sha256,
            listing.Size,
            listing.PakVersion,
            listing.MountPoint,
            files,
            spacerig,
            cave,
            files.Any(file => Path.GetFileName(file)
                .Equals("AssetRegistry.bin", StringComparison.OrdinalIgnoreCase)),
            warnings);
    }

    /// <summary>Extracts selected entries through the codec, translating codec failures into
    /// <see cref="DrgPakException"/> with their stable code preserved.</summary>
    internal static async Task ExtractInAsync(
        IDrgPakCodec codec,
        string pakPath,
        IReadOnlyList<DrgPakExtractEntry> entries,
        string outputDirectory,
        string workDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        try
        {
            await codec.ExtractAsync(pakPath, entries, outputDirectory, workDirectory, ct)
                .ConfigureAwait(false);
        }
        catch (DrgPakException)
        {
            throw;
        }
        catch (DrgPakCodecException exception)
        {
            throw new DrgPakException(
                $"Cannot extract from '{pakPath}': {exception.Message}",
                exception,
                exception.Code);
        }
    }

    /// <summary>Packs one directory tree through the codec.</summary>
    internal static async Task<DrgPakPackResult> PackInAsync(
        IDrgPakCodec codec,
        string inputDirectory,
        string outputPath,
        string mountPoint,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(codec);
        try
        {
            return await codec.PackAsync(inputDirectory, outputPath, mountPoint, ct)
                .ConfigureAwait(false);
        }
        catch (DrgPakException)
        {
            throw;
        }
        catch (DrgPakCodecException exception)
        {
            throw new DrgPakException(
                $"Cannot pack '{outputPath}': {exception.Message}",
                exception,
                exception.Code);
        }
    }
}
