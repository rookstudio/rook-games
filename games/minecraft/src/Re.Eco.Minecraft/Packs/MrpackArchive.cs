using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Reads a Modrinth <c>.mrpack</c> archive into a pure <see cref="InspectedPack"/> without
/// mutating anything: it parses <c>modrinth.index.json</c>, maps each declared file into a governed
/// download with its published mirrors, digests and exact size, and collects the archive's own
/// <c>overrides/</c> and <c>client-overrides/</c> entries as staged overrides. Every path is proven
/// confined and every entry proven a regular file before it is described, so a traversal, symlink,
/// zip-bomb or oversized archive is refused here — before the planner ever turns it into effects.
///
/// <para>Inspection is deliberately separate from apply: the launcher shows a person the roots,
/// files, bytes and conflicts this returns, and only then does a reconciliation fetch and stage
/// them. Nothing here reaches the network or touches the target instance.</para></summary>
internal static class MrpackArchive
{
    private const string Index = "modrinth.index.json";
    private const long MaxIndexBytes = 8L << 20;      // 8 MiB is far past any real index.

    // The manifest keys mrpack's own dependency map uses for the game and its loaders. The game's
    // own component uid is the one root the format names by a key rather than by a uid.
    internal const string MinecraftUid = "net.minecraft";
    private const string Minecraft = "minecraft";
    private static readonly IReadOnlyDictionary<string, string> LoaderUids =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fabric-loader"] = "net.fabricmc.fabric-loader",
            ["quilt-loader"] = "org.quiltmc.quilt-loader",
            ["forge"] = "net.minecraftforge",
            ["neoforge"] = "net.neoforged",
        };

    // Only the two override roots mrpack defines; server-only overrides are ignored on a client.
    private const string Overrides = "overrides/";
    private const string ClientOverrides = "client-overrides/";
    private const string ServerOverrides = "server-overrides/";

    /// <summary>Inspects a <c>.mrpack</c> file at <paramref name="path"/>.</summary>
    public static async Task<InspectedPack> InspectAsync(
        string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await InspectAsync(stream, ct).ConfigureAwait(false);
    }

    /// <summary>Inspects a <c>.mrpack</c> archive read from <paramref name="stream"/>. The stream is
    /// read fully into memory first, because a <see cref="ZipArchive"/> over a non-seekable stream
    /// cannot bound an entry before reading it, and bounding is the whole point.</summary>
    public static async Task<InspectedPack> InspectAsync(
        Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        buffer.Position = 0;

        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = ReadIndex(archive);

        var conflicts = new List<string>();
        var downloads = new List<PackDownload>();
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files ?? [])
        {
            // A server-only file has nothing to install on a client and is skipped rather than
            // pinned; every other declared file must resolve to an exact governed download.
            if (string.Equals(file.Env?.Client, "unsupported", StringComparison.Ordinal))
                continue;
            var target = PackArchiveGuard.Confine(file.Path, conflicts);
            if (target is null)
                continue;
            if (!seenTargets.Add(target))
            {
                conflicts.Add($"duplicate file target '{file.Path}'");
                continue;
            }

            var mirrors = Mirrors(file.Downloads, target, conflicts);
            if (mirrors.Count == 0)
                continue;
            downloads.Add(new PackDownload(
                target, mirrors, Hashes(file.Hashes), file.FileSize));
        }

        var overrides = CollectOverrides(archive, seenTargets, conflicts, ct);
        var roots = Roots(manifest.Dependencies, conflicts);

        return new InspectedPack(
            "mrpack",
            manifest.Name ?? string.Empty,
            manifest.VersionId ?? string.Empty,
            // mrpack has no project id of its own; a stable slug from the name keeps the pack
            // addressable without inventing an identity the manifest never published.
            PackArchiveGuard.Slug(manifest.Name),
            roots,
            downloads,
            overrides,
            conflicts);
    }

    private static MrpackIndex ReadIndex(ZipArchive archive)
    {
        var entry = archive.GetEntry(Index)
            ?? throw new PackResolutionException(
                $"The archive has no '{Index}'; it is not a Modrinth modpack.");
        if (entry.Length > MaxIndexBytes)
            throw new PackResolutionException($"'{Index}' is larger than the {MaxIndexBytes}-byte limit.");

        using var reader = entry.Open();
        using var bounded = new MemoryStream();
        PackArchiveGuard.CopyBounded(reader, bounded, MaxIndexBytes);
        MrpackIndex? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<MrpackIndex>(bounded.ToArray());
        }
        catch (JsonException exception)
        {
            throw new PackResolutionException($"'{Index}' is not valid JSON: {exception.Message}");
        }

        if (manifest is null)
            throw new PackResolutionException($"'{Index}' is empty.");
        if (manifest.FormatVersion != 1)
            throw new PackResolutionException(
                $"Unsupported mrpack formatVersion {manifest.FormatVersion}; only 1 is understood.");
        if (!string.Equals(manifest.Game, "minecraft", StringComparison.Ordinal))
            throw new PackResolutionException(
                $"The pack targets game '{manifest.Game}', not Minecraft.");
        return manifest;
    }

    private static IReadOnlyList<PackOverride> CollectOverrides(
        ZipArchive archive,
        HashSet<string> seenTargets,
        List<string> conflicts,
        CancellationToken ct)
    {
        var overrides = new List<PackOverride>();
        long total = 0;
        var entries = 0;
        // client-overrides win over overrides for the same target, so map by target and let the
        // more specific root replace the shared one.
        var byTarget = new Dictionary<string, PackOverride>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (++entries > PackArchiveGuard.MaxEntries)
                throw new PackResolutionException(
                    $"The archive has more than {PackArchiveGuard.MaxEntries} entries.");

            var raw = entry.FullName;
            if (raw.EndsWith('/'))
                continue; // a directory entry stages nothing
            var root = raw.StartsWith(ClientOverrides, StringComparison.Ordinal) ? ClientOverrides
                : raw.StartsWith(Overrides, StringComparison.Ordinal) ? Overrides
                : null;
            if (root is null)
            {
                // A server override is intentionally ignored on a client; anything else that is
                // not the index and not an override is left alone.
                continue;
            }

            if (PackArchiveGuard.IsUnsupportedEntry(entry))
            {
                conflicts.Add($"override '{raw}' is not a regular file");
                continue;
            }
            if (entry.Length < 0 || entry.Length > PackArchiveGuard.MaxEntryBytes)
            {
                conflicts.Add($"override '{raw}' exceeds its size limit");
                continue;
            }
            total += entry.Length;
            if (total > PackArchiveGuard.MaxTotalBytes)
                throw new PackResolutionException(
                    $"The archive's decompressed overrides exceed {PackArchiveGuard.MaxTotalBytes} bytes.");

            var relative = raw[root.Length..];
            var target = PackArchiveGuard.Confine(relative, conflicts);
            if (target is null)
                continue;

            var hashes = PackArchiveGuard.Sha512Of(entry);
            var item = new PackOverride(raw, target, hashes, entry.Length);
            // A client override supersedes a plain override for the same target; a same-root
            // collision is a real conflict.
            if (byTarget.TryGetValue(target, out var existing))
            {
                var existingClient = existing.ArchiveEntry.StartsWith(
                    ClientOverrides, StringComparison.Ordinal);
                var thisClient = root == ClientOverrides;
                if (existingClient == thisClient)
                {
                    conflicts.Add($"duplicate override target '{target}'");
                    continue;
                }
                if (thisClient)
                    byTarget[target] = item;
                continue;
            }
            byTarget[target] = item;
        }

        foreach (var item in byTarget.Values)
        {
            if (seenTargets.Contains(item.Target))
            {
                conflicts.Add($"override target '{item.Target}' collides with a downloaded file");
                continue;
            }
            overrides.Add(item);
        }
        return overrides;
    }

    private static IReadOnlyList<PackComponentRoot> Roots(
        IReadOnlyDictionary<string, string>? dependencies, List<string> conflicts)
    {
        var roots = new List<PackComponentRoot>();
        if (dependencies is null || !dependencies.TryGetValue(Minecraft, out var minecraft)
            || string.IsNullOrWhiteSpace(minecraft))
        {
            conflicts.Add("the pack declares no Minecraft version");
            return roots;
        }
        roots.Add(new PackComponentRoot(MinecraftUid, minecraft));

        foreach (var (key, version) in dependencies)
        {
            if (string.Equals(key, Minecraft, StringComparison.Ordinal))
                continue;
            if (!LoaderUids.TryGetValue(key, out var uid))
            {
                conflicts.Add($"unknown pack dependency '{key}'");
                continue;
            }
            if (string.IsNullOrWhiteSpace(version))
            {
                conflicts.Add($"dependency '{key}' has no version");
                continue;
            }
            roots.Add(new PackComponentRoot(uid, version));
        }
        return roots;
    }

    private static IReadOnlyList<Uri> Mirrors(
        IReadOnlyList<string>? downloads, string path, List<string> conflicts)
    {
        var mirrors = new List<Uri>();
        foreach (var download in downloads ?? [])
        {
            if (!Uri.TryCreate(download, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo))
                continue;
            mirrors.Add(uri);
        }
        if (mirrors.Count == 0)
            conflicts.Add($"file '{path}' has no usable HTTPS download");
        return mirrors;
    }

    private static IReadOnlyDictionary<string, string> Hashes(MrpackHashes? hashes)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(hashes?.Sha512))
            map["sha512"] = hashes.Sha512!.ToLowerInvariant();
        // Read as well as written: the planner accepts a sha256-only promise, so a reader that
        // dropped it would refuse a pack this launcher itself exported.
        if (!string.IsNullOrWhiteSpace(hashes?.Sha256))
            map["sha256"] = hashes.Sha256!.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(hashes?.Sha1))
            map["sha1"] = hashes.Sha1!.ToLowerInvariant();
        return map;
    }

    /// <summary>The dependency key a component uid is published under in an mrpack, or null when the
    /// format has no key for it. The mapping is one decision, so it lives with the half that reads
    /// it: an export names exactly the keys an import resolves.</summary>
    internal static string? DependencyKey(string uid)
    {
        if (string.Equals(uid, MinecraftUid, StringComparison.Ordinal))
            return Minecraft;
        foreach (var (key, value) in LoaderUids)
            if (string.Equals(value, uid, StringComparison.Ordinal))
                return key;
        return null;
    }

    private sealed record MrpackIndex
    {
        [JsonPropertyName("formatVersion")]
        public int FormatVersion { get; init; }

        [JsonPropertyName("game")]
        public string? Game { get; init; }

        [JsonPropertyName("versionId")]
        public string? VersionId { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("files")]
        public IReadOnlyList<MrpackFile>? Files { get; init; }

        [JsonPropertyName("dependencies")]
        public IReadOnlyDictionary<string, string>? Dependencies { get; init; }
    }

    private sealed record MrpackFile
    {
        [JsonPropertyName("path")]
        public string? Path { get; init; }

        [JsonPropertyName("hashes")]
        public MrpackHashes? Hashes { get; init; }

        [JsonPropertyName("env")]
        public MrpackEnv? Env { get; init; }

        [JsonPropertyName("downloads")]
        public IReadOnlyList<string>? Downloads { get; init; }

        [JsonPropertyName("fileSize")]
        public long FileSize { get; init; }
    }

    private sealed record MrpackHashes
    {
        [JsonPropertyName("sha1")]
        public string? Sha1 { get; init; }

        [JsonPropertyName("sha256")]
        public string? Sha256 { get; init; }

        [JsonPropertyName("sha512")]
        public string? Sha512 { get; init; }
    }

    private sealed record MrpackEnv
    {
        [JsonPropertyName("client")]
        public string? Client { get; init; }

        [JsonPropertyName("server")]
        public string? Server { get; init; }
    }
}
