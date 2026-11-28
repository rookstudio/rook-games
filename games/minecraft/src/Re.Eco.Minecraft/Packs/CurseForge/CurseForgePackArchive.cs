using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>Reads a CurseForge modpack archive into an <see cref="InspectedPack"/>. Unlike an mrpack
/// or a Prism export, a CurseForge pack does not describe its files: its <c>manifest.json</c> names
/// each one only by a <c>projectID</c>/<c>fileID</c> pair, so this inspector reaches the CurseForge
/// API — through the injected resolver, the one network-touching seam of a CF import — to turn each
/// pair into a governed download with its published digest, exact size and the file name that
/// decides where it lands. That network reach is why a CF pack is inspected on the keyed, consented
/// import path rather than the offline dispatcher every other format shares.
///
/// <para>The archive's own <c>overrides/</c> tree is staged exactly as an mrpack's is: every file
/// under it becomes an override addressed by its own digest, admitted from the archive without a
/// fetch. The same confinement, bounding and regular-file guards refuse a traversal, symlink,
/// zip-bomb or oversized entry before the planner turns anything into effects.</para></summary>
internal sealed class CurseForgePackArchive
{
    internal const string Manifest = "manifest.json";
    private const long MaxManifestBytes = 8L << 20;
    private const string DefaultOverrideRoot = "overrides";

    // CurseForge's class ids for the content kinds a client installs, and the loader directory each
    // lands in. A mod is 6, a resource pack 12, a shader pack 6552; anything else (or an unread
    // class id) defaults to mods/, exactly where the file would go if the class were unknown.
    private const int ModsClass = 6;
    private const int ResourcePacksClass = 12;
    private const int ShaderPacksClass = 6552;

    // The loader ids CurseForge writes into a manifest's modLoaders list, as a "name-version" pair;
    // the name maps to the component uid the rest of the ecosystem already speaks.
    private static readonly IReadOnlyDictionary<string, string> LoaderUids =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["forge"] = "net.minecraftforge",
            ["fabric"] = "net.fabricmc.fabric-loader",
            ["quilt"] = "org.quiltmc.quilt-loader",
            ["neoforge"] = "net.neoforged",
        };

    private const string MinecraftUid = "net.minecraft";

    private readonly ICurseForgePackResolver _resolver;

    public CurseForgePackArchive(ICurseForgePackResolver resolver) =>
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));

    /// <summary>Inspects a CurseForge pack at <paramref name="path"/>.</summary>
    public async Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await InspectAsync(stream, ct).ConfigureAwait(false);
    }

    /// <summary>Inspects a CurseForge pack read from <paramref name="stream"/>. The stream is read
    /// fully into memory first, because a <see cref="ZipArchive"/> over a non-seekable stream cannot
    /// bound an entry before reading it.</summary>
    public async Task<InspectedPack> InspectAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
        buffer.Position = 0;

        using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = ReadManifest(archive);

        var conflicts = new List<string>();
        var roots = Roots(manifest, conflicts);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var downloads = await ResolveFilesAsync(manifest, seenTargets, conflicts, ct)
            .ConfigureAwait(false);
        var overrideRoot = string.IsNullOrWhiteSpace(manifest.Overrides)
            ? DefaultOverrideRoot
            : manifest.Overrides!;
        var overrides = CollectOverrides(archive, overrideRoot, seenTargets, conflicts, ct);

        return new InspectedPack(
            "curseforge",
            string.IsNullOrWhiteSpace(manifest.Name) ? string.Empty : manifest.Name!,
            string.IsNullOrWhiteSpace(manifest.Version) ? string.Empty : manifest.Version!,
            // CurseForge has no stable project id in the manifest; a slug from the name keeps the
            // pack addressable without inventing an identity the manifest never published.
            PackArchiveGuard.Slug(manifest.Name),
            roots,
            downloads,
            overrides,
            conflicts);
    }

    private CfManifest ReadManifest(ZipArchive archive)
    {
        var entry = archive.GetEntry(Manifest)
            ?? throw new PackResolutionException(
                $"The archive has no '{Manifest}'; it is not a CurseForge modpack.");
        if (entry.Length > MaxManifestBytes)
            throw new PackResolutionException(
                $"'{Manifest}' is larger than the {MaxManifestBytes}-byte limit.");

        using var reader = entry.Open();
        using var bounded = new MemoryStream();
        PackArchiveGuard.CopyBounded(reader, bounded, MaxManifestBytes);
        CfManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<CfManifest>(bounded.ToArray());
        }
        catch (JsonException exception)
        {
            throw new PackResolutionException($"'{Manifest}' is not valid JSON: {exception.Message}");
        }

        if (manifest is null)
            throw new PackResolutionException($"'{Manifest}' is empty.");
        if (!string.Equals(manifest.ManifestType, "minecraftModpack", StringComparison.Ordinal))
            throw new PackResolutionException(
                $"'{Manifest}' declares manifestType '{manifest.ManifestType}', not a Minecraft "
                + "modpack.");
        return manifest;
    }

    private static IReadOnlyList<PackComponentRoot> Roots(CfManifest manifest, List<string> conflicts)
    {
        var roots = new List<PackComponentRoot>();
        var version = manifest.Minecraft?.Version;
        if (string.IsNullOrWhiteSpace(version))
        {
            conflicts.Add("the pack declares no Minecraft version");
            return roots;
        }
        roots.Add(new PackComponentRoot(MinecraftUid, version!));

        foreach (var loader in manifest.Minecraft?.ModLoaders ?? [])
        {
            if (string.IsNullOrWhiteSpace(loader.Id))
                continue;
            // CurseForge writes a loader as "name-version"; the name before the first hyphen maps to
            // a component uid, the rest is the loader version.
            var split = loader.Id.IndexOf('-', StringComparison.Ordinal);
            if (split <= 0 || split >= loader.Id.Length - 1)
            {
                conflicts.Add($"loader '{loader.Id}' is not a recognized name-version pair");
                continue;
            }
            var name = loader.Id[..split];
            var loaderVersion = loader.Id[(split + 1)..];
            if (!LoaderUids.TryGetValue(name, out var uid))
            {
                conflicts.Add($"unknown loader '{name}'");
                continue;
            }
            roots.Add(new PackComponentRoot(uid, loaderVersion));
        }
        return roots;
    }

    private async Task<IReadOnlyList<PackDownload>> ResolveFilesAsync(
        CfManifest manifest,
        HashSet<string> seenTargets,
        List<string> conflicts,
        CancellationToken ct)
    {
        var downloads = new List<PackDownload>();
        foreach (var file in manifest.Files ?? [])
        {
            ct.ThrowIfCancellationRequested();
            if (file.ProjectId <= 0 || file.FileId <= 0)
            {
                conflicts.Add($"file entry {file.ProjectId}/{file.FileId} has no numeric ids");
                continue;
            }

            var resolved = await _resolver.ResolveAsync(file.ProjectId, file.FileId, ct)
                .ConfigureAwait(false);
            if (resolved is null)
            {
                // The author opted this file out of third-party distribution, so it cannot be
                // fetched under a promise. A conflict blocks the import rather than silently
                // dropping a file the pack is built from.
                conflicts.Add(
                    $"file {file.ProjectId}/{file.FileId} cannot be downloaded (the author opted out "
                    + "of third-party distribution)");
                continue;
            }
            if (resolved.Hashes.Count == 0)
            {
                conflicts.Add(
                    $"file {file.ProjectId}/{file.FileId} publishes no digest to fetch it under");
                continue;
            }

            var target = Directory(resolved.ClassId) + "/" + resolved.FileName;
            var confined = PackArchiveGuard.Confine(target, conflicts);
            if (confined is null)
                continue;
            if (!seenTargets.Add(confined))
            {
                conflicts.Add($"duplicate file target '{confined}'");
                continue;
            }
            downloads.Add(new PackDownload(
                confined,
                [resolved.DownloadUrl],
                resolved.Hashes,
                resolved.ExactSize,
                ProviderProjectId: file.ProjectId.ToString(),
                ProviderVersionId: file.FileId.ToString()));
        }
        return downloads;
    }

    private static string Directory(int? classId) => classId switch
    {
        ResourcePacksClass => "resourcepacks",
        ShaderPacksClass => "shaderpacks",
        // Mods, an unknown class, or an unread one all land where a loader reads mods.
        _ => "mods",
    };

    private static IReadOnlyList<PackOverride> CollectOverrides(
        ZipArchive archive,
        string overrideRoot,
        HashSet<string> seenTargets,
        List<string> conflicts,
        CancellationToken ct)
    {
        // Normalize the manifest's override root to a directory prefix, so "overrides" and
        // "overrides/" both strip cleanly back to the confined target.
        var root = overrideRoot.EndsWith('/') ? overrideRoot : overrideRoot + "/";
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
            if (!raw.StartsWith(root, StringComparison.Ordinal))
                continue; // the manifest and anything outside the override root is not staged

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
            var item = new PackOverride(raw, target, PackArchiveGuard.Sha512Of(entry), entry.Length);
            if (!byTarget.TryAdd(target, item))
            {
                conflicts.Add($"duplicate override target '{target}'");
                continue;
            }
        }

        var overrides = new List<PackOverride>();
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

    private sealed record CfManifest
    {
        [JsonPropertyName("minecraft")]
        public CfMinecraft? Minecraft { get; init; }

        [JsonPropertyName("manifestType")]
        public string? ManifestType { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("version")]
        public string? Version { get; init; }

        [JsonPropertyName("files")]
        public IReadOnlyList<CfManifestFile>? Files { get; init; }

        [JsonPropertyName("overrides")]
        public string? Overrides { get; init; }
    }

    private sealed record CfMinecraft
    {
        [JsonPropertyName("version")]
        public string? Version { get; init; }

        [JsonPropertyName("modLoaders")]
        public IReadOnlyList<CfModLoader>? ModLoaders { get; init; }
    }

    private sealed record CfModLoader
    {
        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("primary")]
        public bool Primary { get; init; }
    }

    private sealed record CfManifestFile
    {
        [JsonPropertyName("projectID")]
        public int ProjectId { get; init; }

        [JsonPropertyName("fileID")]
        public int FileId { get; init; }

        [JsonPropertyName("required")]
        public bool Required { get; init; } = true;
    }
}
