using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Reads a Prism Launcher / MultiMC exported instance <c>.zip</c> into a pure
/// <see cref="InspectedPack"/> without mutating anything. Prism carries no download manifest: its
/// component list (<c>mmc-pack.json</c>) names the game and loader versions, and the instance's real
/// files live under a <c>.minecraft/</c> (or <c>minecraft/</c>) directory inside the archive. So a
/// Prism import declares no fetches — it stages every game file as an override addressed by its own
/// digest, exactly the way an mrpack's <c>overrides/</c> are — and needs neither the network nor an
/// API key. The same confinement, bounding and regular-file guards refuse a traversal, symlink,
/// zip-bomb or oversized entry here, before the planner turns anything into effects.
///
/// <para>A component whose uid is the game or a known loader becomes a component root; Prism's
/// auto-managed dependency components (LWJGL, the Fabric intermediary mapping, and the like) are
/// resolved by the engine from the loader root and are deliberately not pinned here.</para></summary>
internal static class PrismInstanceArchive
{
    internal const string ComponentIndex = "mmc-pack.json";
    internal const string InstanceConfig = "instance.cfg";
    private const long MaxIndexBytes = 8L << 20;

    // Prism's own component uids for the game and the loaders this ecosystem installs. The values
    // match the component-root uids the rest of the ecosystem already speaks, so a Prism import
    // resolves the same roots an mrpack does. Every other uid (org.lwjgl3, net.fabricmc.intermediary,
    // org.quiltmc.hashed, …) is an auto-managed dependency the engine derives from a loader root.
    private const string MinecraftUid = "net.minecraft";
    private static readonly IReadOnlySet<string> LoaderUids = new HashSet<string>(StringComparer.Ordinal)
    {
        "net.fabricmc.fabric-loader",
        "org.quiltmc.quilt-loader",
        "net.minecraftforge",
        "net.neoforged",
        "com.mumfrey.liteloader",
    };

    // The two spellings Prism and MultiMC have used for the instance's game directory inside an
    // export. A file under either is a game file to stage as an override.
    private static readonly string[] GameRoots = ["minecraft/", ".minecraft/"];

    /// <summary>Inspects a Prism instance archive at <paramref name="path"/>.</summary>
    public static async Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await InspectAsync(stream, ct).ConfigureAwait(false);
    }

    /// <summary>Inspects a Prism instance archive read from <paramref name="stream"/>. The stream is
    /// read fully into memory first, because a <see cref="ZipArchive"/> over a non-seekable stream
    /// cannot bound an entry before reading it.</summary>
    public static async Task<InspectedPack> InspectAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        buffer.Position = 0;

        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
        var index = ReadIndex(archive);

        var conflicts = new List<string>();
        var roots = Roots(index.Components, conflicts);
        var gameRoot = FindGameRoot(archive);
        var name = ReadInstanceName(archive) ?? "Prism Instance";
        var overrides = gameRoot is null
            ? []
            : CollectOverrides(archive, gameRoot, conflicts, ct);

        return new InspectedPack(
            "prism",
            name,
            // Prism's format version stands in for a pack version the export never publishes.
            index.FormatVersion.ToString(),
            // Prism has no project id of its own; a stable slug from the instance name keeps the pack
            // addressable without inventing an identity the export never published.
            PackArchiveGuard.Slug(name),
            roots,
            // A Prism instance declares no remote downloads: every file it carries is staged.
            [],
            overrides,
            conflicts);
    }

    private static PrismPack ReadIndex(ZipArchive archive)
    {
        var entry = archive.GetEntry(ComponentIndex)
            ?? throw new PackResolutionException(
                $"The archive has no '{ComponentIndex}'; it is not a Prism or MultiMC instance.");
        if (entry.Length > MaxIndexBytes)
            throw new PackResolutionException(
                $"'{ComponentIndex}' is larger than the {MaxIndexBytes}-byte limit.");

        using var reader = entry.Open();
        using var bounded = new MemoryStream();
        PackArchiveGuard.CopyBounded(reader, bounded, MaxIndexBytes);
        PrismPack? pack;
        try
        {
            pack = JsonSerializer.Deserialize<PrismPack>(bounded.ToArray());
        }
        catch (JsonException exception)
        {
            throw new PackResolutionException(
                $"'{ComponentIndex}' is not valid JSON: {exception.Message}");
        }

        if (pack is null)
            throw new PackResolutionException($"'{ComponentIndex}' is empty.");
        return pack;
    }

    private static IReadOnlyList<PackComponentRoot> Roots(
        IReadOnlyList<PrismComponent>? components, List<string> conflicts)
    {
        var roots = new List<PackComponentRoot>();
        string? minecraft = null;
        foreach (var component in components ?? [])
        {
            if (string.IsNullOrWhiteSpace(component.Uid))
                continue;
            if (string.Equals(component.Uid, MinecraftUid, StringComparison.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(component.Version))
                {
                    conflicts.Add("the Minecraft component has no version");
                    continue;
                }
                minecraft = component.Version;
                continue;
            }
            if (!LoaderUids.Contains(component.Uid))
                continue; // an auto-managed dependency component; the engine derives it
            if (string.IsNullOrWhiteSpace(component.Version))
            {
                conflicts.Add($"loader component '{component.Uid}' has no version");
                continue;
            }
            roots.Add(new PackComponentRoot(component.Uid, component.Version));
        }

        if (minecraft is null)
        {
            conflicts.Add("the pack declares no Minecraft version");
            return roots;
        }
        // Minecraft first, as every other root ordering expects.
        roots.Insert(0, new PackComponentRoot(MinecraftUid, minecraft));
        return roots;
    }

    private static string? FindGameRoot(ZipArchive archive)
    {
        foreach (var root in GameRoots)
            if (archive.Entries.Any(entry =>
                entry.FullName.StartsWith(root, StringComparison.Ordinal)))
                return root;
        return null;
    }

    private static IReadOnlyList<PackOverride> CollectOverrides(
        ZipArchive archive,
        string gameRoot,
        List<string> conflicts,
        CancellationToken ct)
    {
        var overrides = new List<PackOverride>();
        var byTarget = new Dictionary<string, PackOverride>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        var entries = 0;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (++entries > PackArchiveGuard.MaxEntries)
                throw new PackResolutionException(
                    $"The archive has more than {PackArchiveGuard.MaxEntries} entries.");

            var raw = entry.FullName;
            if (raw.EndsWith('/'))
                continue; // a directory entry stages nothing
            if (!raw.StartsWith(gameRoot, StringComparison.Ordinal))
                continue; // instance metadata lives outside the game directory and is not staged

            if (PackArchiveGuard.IsUnsupportedEntry(entry))
            {
                conflicts.Add($"file '{raw}' is not a regular file");
                continue;
            }
            if (entry.Length < 0 || entry.Length > PackArchiveGuard.MaxEntryBytes)
            {
                conflicts.Add($"file '{raw}' exceeds its size limit");
                continue;
            }
            total += entry.Length;
            if (total > PackArchiveGuard.MaxTotalBytes)
                throw new PackResolutionException(
                    $"The archive's decompressed files exceed {PackArchiveGuard.MaxTotalBytes} bytes.");

            var relative = raw[gameRoot.Length..];
            var target = PackArchiveGuard.Confine(relative, conflicts);
            if (target is null)
                continue;

            var item = new PackOverride(raw, target, PackArchiveGuard.Sha512Of(entry), entry.Length);
            if (!byTarget.TryAdd(target, item))
            {
                conflicts.Add($"duplicate file target '{target}'");
                continue;
            }
        }

        overrides.AddRange(byTarget.Values);
        return overrides;
    }

    private static string? ReadInstanceName(ZipArchive archive)
    {
        var entry = archive.GetEntry(InstanceConfig);
        if (entry is null || entry.Length > MaxIndexBytes)
            return null;

        using var reader = entry.Open();
        using var bounded = new MemoryStream();
        PackArchiveGuard.CopyBounded(reader, bounded, MaxIndexBytes);
        var text = Encoding.UTF8.GetString(bounded.ToArray());
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("name=", StringComparison.Ordinal))
            {
                var value = trimmed["name=".Length..].Trim();
                if (value.Length > 0)
                    return value;
            }
        }
        return null;
    }

    private sealed record PrismPack
    {
        [JsonPropertyName("formatVersion")]
        public int FormatVersion { get; init; }

        [JsonPropertyName("components")]
        public IReadOnlyList<PrismComponent>? Components { get; init; }
    }

    private sealed record PrismComponent
    {
        [JsonPropertyName("uid")]
        public string? Uid { get; init; }

        [JsonPropertyName("version")]
        public string? Version { get; init; }
    }
}
