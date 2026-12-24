using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Eco.Minecraft.Packs.CurseForge;

namespace Re.Eco.Minecraft.Packs;

internal static class PackDesiredStatePlanner
{
    private static readonly string[] UserOwnedPrefixes =
        ["saves/", "config/", "screenshots/", "resourcepacks/", "shaderpacks/"];

    // The pack formats this planner understands, on both the import and the export path: each
    // resolves to the same InspectedPack shape a plan consumes, and each has a deterministic writer.
    private static readonly IReadOnlySet<string> KnownFormats =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "mrpack", "prism", "curseforge" };

    /// <summary>Whether <paramref name="format"/> is a pack format this planner can import and
    /// export. The surface validates against this before choosing an export writer.</summary>
    public static bool IsKnownFormat(string format) =>
        !string.IsNullOrWhiteSpace(format) && KnownFormats.Contains(format);

    /// <summary>The export formats, for a surface listing them in help or a refusal.</summary>
    public static IReadOnlyList<string> ExportFormats => [.. KnownFormats.OrderBy(f => f, StringComparer.Ordinal)];
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static PendingPackRevision PlanImport(
        InspectedPack pack,
        MinecraftPackDesiredState? current = null,
        PackImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pack);
        options ??= new PackImportOptions();
        ValidateIdentity(pack);
        if (pack.Conflicts.Count != 0)
            throw new PackResolutionException("The inspected pack reports unresolved conflicts.");

        var roots = pack.ComponentRoots
            .Select(root => new PackComponentRoot(
                Required(root.Uid, "component uid"),
                Required(root.Version, "component version")))
            .Distinct()
            .OrderBy(root => root.Uid, StringComparer.Ordinal)
            .ThenBy(root => root.Version, StringComparer.Ordinal)
            .ToArray();
        if (roots.Length == 0)
            throw new PackResolutionException("A pack must declare at least one component root.");

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var downloads = pack.Downloads.Select(download =>
        {
            var target = Confined(download.Target);
            if (Custody(target) == PackOverrideCustody.UserOwned
                && PackGenerationSteps.AssetKind(target) is null)
                throw new PackResolutionException(
                    $"Download '{target}' cannot be installed in protected storage.");
            Claim(targets, target);
            var mirrors = ValidateMirrors(download.Mirrors);
            return new PlannedPackDownload(
                target,
                mirrors,
                Promise(download.Hashes),
                Positive(download.ExactSize),
                // Carried through untouched so a CurseForge export can name the file again; never
                // hashed into the generation (see CanonicalPack), so a mixed set keeps one identity.
                download.ProviderProjectId,
                download.ProviderVersionId);
        }).OrderBy(download => download.Target, StringComparer.Ordinal).ToArray();

        var overrides = pack.Overrides.Select(item =>
        {
            var archiveEntry = Confined(item.ArchiveEntry);
            var target = Confined(item.Target);
            Claim(targets, target);
            var custody = Custody(target);
            if (custody == PackOverrideCustody.UserOwned && !options.AllowUserOwnedOverrides)
                throw new PackResolutionException(
                    $"Override '{target}' enters user-owned storage without explicit consent.");
            if (item.ExistingTarget && !options.ReplaceExisting)
                throw new PackResolutionException(
                    $"Override '{target}' already exists and requires explicit replacement consent; "
                    + "re-run with --replace to overwrite it.");
            return new PlannedPackOverride(
                archiveEntry,
                target,
                Promise(item.Hashes),
                Positive(item.ExactSize),
                custody,
                item.ExistingTarget);
        }).OrderBy(item => item.Target, StringComparer.Ordinal).ToArray();

        // The canonical form projects each download to exactly the fields that decide its identity
        // — target, mirrors, promise, size — and NOT the provider ids. A generation is what to
        // fetch and place; the CurseForge ids are only how one format names the same file, so they
        // must not change the generation hash. An override is projected likewise, without its
        // ReplaceExisting flag: whether a target already exists is instance-local disk state, so the
        // same pack imported into a clean or a dirty instance resolves the one same generation. This
        // keeps existing generations valid and the determinism/round-trip tests unaffected while the
        // recipe still carries the ids and the consent flag.
        var canonical = new CanonicalPack(pack.Format, pack.Name, pack.Version, pack.ProjectId,
            roots,
            [.. downloads.Select(d => new CanonicalDownload(d.Target, d.Mirrors, d.Promise, d.ExactSize))],
            [.. overrides.Select(o => new CanonicalOverride(
                o.ArchiveEntry, o.Target, o.Promise, o.ExactSize, o.Custody))]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical, Json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var provenance = new PackProvenance(
            pack.Format,
            pack.ProjectId,
            pack.Version,
            "sha256:" + generation,
            pack.Name);
        var recipe = new PackGenerationRecipe(generation, roots, downloads, overrides);
        var entries = new List<PackGenerationEntry>(
            current?.Generations ?? Array.Empty<PackGenerationEntry>());
        var existing = entries.FindIndex(entry =>
            string.Equals(entry.Generation, generation, StringComparison.Ordinal));
        var recorded = new PackGenerationEntry(
            generation,
            provenance,
            recipe,
            Pinned: existing >= 0 && entries[existing].Pinned);
        if (existing >= 0)
            entries[existing] = recorded;
        else
            entries.Add(recorded);
        return new PendingPackRevision(
            new MinecraftPackDesiredState
            {
                Revision = checked((current?.Revision ?? 0) + 1),
                ActiveGeneration = current?.ActiveGeneration,
                PreviousGeneration = current?.PreviousGeneration,
                PendingGeneration = generation,
                Generations = entries,
            },
            recipe);
    }

    /// <summary>Writes the active generation as a real modpack in one of the supported formats,
    /// deterministically. The format decides both what the archive declares and which bytes it must
    /// embed: mrpack and curseforge are URL/id manifests that embed only user overrides, while a
    /// Prism export is a byte bundle that embeds every file. Every embedded file's bytes are a pure
    /// function of the digest the recipe fixed, resolved through <paramref name="openBlob"/> (the
    /// caller backs it with the content store), and entries are written in the recipe's sorted order
    /// under a fixed timestamp, so the same desired state produces the same archive on any machine.</summary>
    /// <param name="recipe">The active generation to export.</param>
    /// <param name="provenance">The pack's published identity, written into the archive.</param>
    /// <param name="format">One of <c>mrpack</c>, <c>curseforge</c>, <c>prism</c>.</param>
    /// <param name="openBlob">Opens a readable stream of one blob's bytes by its promise; required
    /// only when the format embeds files (see <see cref="EmbeddedBlobPromises"/>). Streams returned
    /// are disposed by this method.</param>
    public static byte[] Export(
        PackGenerationRecipe recipe,
        PackProvenance provenance,
        string format,
        Func<string, Stream>? openBlob = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        return format.ToLowerInvariant() switch
        {
            "mrpack" => ExportMrpack(recipe, provenance, openBlob),
            "prism" => ExportPrism(recipe, provenance, openBlob),
            "curseforge" => ExportCurseForge(recipe, provenance, openBlob),
            _ => throw new PackResolutionException(
                $"Export format '{format}' is not supported. Supported: "
                + string.Join(", ", KnownFormats) + "."),
        };
    }

    /// <summary>The promises of every blob the chosen format embeds as bytes, so the caller can
    /// prove the content store still holds them and refuse with a clean diagnostic before writing.
    /// mrpack and curseforge embed only overrides (their downloads are named by URL/id); Prism is a
    /// byte bundle and embeds every download and override.</summary>
    public static IReadOnlyList<string> EmbeddedBlobPromises(
        PackGenerationRecipe recipe, string format)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        var overrides = recipe.Overrides.Select(item => item.Promise);
        return format.ToLowerInvariant() switch
        {
            "prism" => [.. recipe.Downloads.Select(d => d.Promise).Concat(overrides)],
            "mrpack" or "curseforge" => [.. overrides],
            _ => throw new PackResolutionException(
                $"Export format '{format}' is not supported. Supported: "
                + string.Join(", ", KnownFormats) + "."),
        };
    }

    /// <summary>Writes the active generation as a real <c>.mrpack</c>: one deterministic archive
    /// whose index declares the same paths, mirrors, digests and exact sizes the generation was
    /// fetched under, so the file is both what the format means and something this launcher can
    /// inspect and import again. A generation carrying overrides embeds them from the content store;
    /// with no resolver it is refused rather than written without the files it is named after.</summary>
    private static byte[] ExportMrpack(
        PackGenerationRecipe recipe,
        PackProvenance provenance,
        Func<string, Stream>? openBlob)
    {
        if (recipe.Overrides.Count != 0 && openBlob is null)
            throw new PackResolutionException(
                $"The generation carries {recipe.Overrides.Count} override file(s); their bytes live "
                + "in the archive the pack was imported from rather than in this instance, so an "
                + "export would silently drop them. Refusing rather than writing an incomplete pack.");

        var index = JsonSerializer.SerializeToUtf8Bytes(
            new ExportedPack(
                1,
                "minecraft",
                provenance.Version,
                // A pack published a name; a slug is this launcher's invention, so it is only the
                // fallback for state written before the name was recorded.
                provenance.Name ?? provenance.ProjectId,
                [.. recipe.Downloads.Select(File)],
                Dependencies(recipe.ComponentRoots)),
            Json);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(IndexEntry, CompressionLevel.Optimal);
            entry.LastWriteTime = Epoch;
            using (var stream = entry.Open())
                stream.Write(index);

            // The recipe already sorted the overrides by target, so the archive's entry order is a
            // function of the desired state. Each is written under the canonical overrides/ root the
            // inspector strips back to the same target on the next import.
            foreach (var item in recipe.Overrides)
            {
                var overrideEntry = archive.CreateEntry(OverrideRoot + item.Target, CompressionLevel.Optimal);
                overrideEntry.LastWriteTime = Epoch;
                using var source = openBlob!(item.Promise);
                using var target = overrideEntry.Open();
                source.CopyTo(target);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>Writes the active generation as a Prism/MultiMC instance export: a byte bundle. Its
    /// <c>mmc-pack.json</c> names the game and loader roots, <c>instance.cfg</c> its name, and every
    /// download and override ships as a real file under <c>.minecraft/</c> — Prism carries no
    /// download manifest, so its own inspector reads them all back as overrides of an equivalent
    /// generation. Deterministic: files are written in one sorted order under a fixed timestamp,
    /// their bytes a pure function of the digests the recipe fixed.</summary>
    private static byte[] ExportPrism(
        PackGenerationRecipe recipe,
        PackProvenance provenance,
        Func<string, Stream>? openBlob)
    {
        if (recipe.Downloads.Count + recipe.Overrides.Count != 0 && openBlob is null)
            throw new PackResolutionException(
                "A Prism export bundles every file's bytes, but no content resolver was supplied; "
                + "refusing rather than writing an instance missing its files.");

        var index = JsonSerializer.SerializeToUtf8Bytes(
            new PrismIndex(1, [.. PrismComponents(recipe.ComponentRoots)]), Json);
        // Prism's instance.cfg is an INI file; its inspector reads only the name= line.
        var config = Encoding.UTF8.GetBytes(
            "[General]\nname=" + (provenance.Name ?? provenance.ProjectId) + "\n");

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteBytes(archive, PrismInstanceArchive.ComponentIndex, index);
            WriteBytes(archive, PrismInstanceArchive.InstanceConfig, config);
            // Downloads and overrides share one confined target space (the planner proves it), so
            // one merge sorted by target is a deterministic function of the generation.
            var files = recipe.Downloads.Select(d => (d.Target, d.Promise))
                .Concat(recipe.Overrides.Select(o => (o.Target, o.Promise)))
                .OrderBy(file => file.Target, StringComparer.Ordinal);
            foreach (var (target, promise) in files)
                using (var source = openBlob!(promise))
                    WriteStream(archive, PrismGameRoot + target, source);
        }
        return buffer.ToArray();
    }

    /// <summary>Writes the active generation as a CurseForge modpack: a <c>manifest.json</c> naming
    /// each downloaded file by its numeric CurseForge <c>projectID</c>/<c>fileID</c>, plus an
    /// <c>overrides/</c> tree of the user files. A download without CurseForge ids (Modrinth-sourced
    /// or a mixed set) cannot be named in a manifest, so the export refuses and lists those files
    /// rather than fabricate ids or drop them. Deterministic: files sorted by id, overrides by
    /// target, fixed timestamps.</summary>
    private static byte[] ExportCurseForge(
        PackGenerationRecipe recipe,
        PackProvenance provenance,
        Func<string, Stream>? openBlob)
    {
        var unnameable = recipe.Downloads
            .Where(d => !int.TryParse(d.ProviderProjectId, out _)
                || !int.TryParse(d.ProviderVersionId, out _))
            .Select(d => d.Target)
            .OrderBy(target => target, StringComparer.Ordinal)
            .ToArray();
        if (unnameable.Length != 0)
            throw new PackResolutionException(
                $"A CurseForge manifest names each file by its CurseForge project/file id, but "
                + $"{unnameable.Length} file(s) were not sourced from CurseForge and carry none: "
                + string.Join(", ", unnameable)
                + ". Export to mrpack or Prism (which address files by URL or bytes) instead.");
        if (recipe.Overrides.Count != 0 && openBlob is null)
            throw new PackResolutionException(
                $"The generation carries {recipe.Overrides.Count} override file(s) whose bytes a "
                + "CurseForge export embeds, but no content resolver was supplied; refusing rather "
                + "than writing a pack missing them.");

        var minecraft = recipe.ComponentRoots
            .FirstOrDefault(root => root.Uid == MrpackArchive.MinecraftUid)
            ?? throw new PackResolutionException(
                "The generation declares no Minecraft root, so a CurseForge manifest cannot name a "
                + "game version.");
        var loaders = recipe.ComponentRoots
            .Where(root => root.Uid != MrpackArchive.MinecraftUid)
            .Select((root, position) => new CfExportModLoader(
                CurseForgeLoaderId(root.Uid, root.Version), position == 0))
            .ToArray();
        var files = recipe.Downloads
            .Select(d => new CfExportFile(
                int.Parse(d.ProviderProjectId!), int.Parse(d.ProviderVersionId!), true))
            .OrderBy(file => file.ProjectID).ThenBy(file => file.FileID)
            .ToArray();
        var manifest = JsonSerializer.SerializeToUtf8Bytes(
            new CfExportManifest(
                new CfExportMinecraft(minecraft.Version, loaders),
                "minecraftModpack", 1,
                provenance.Name ?? provenance.ProjectId, provenance.Version, string.Empty,
                files, CfOverrideRoot.TrimEnd('/')),
            Json);

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteBytes(archive, CurseForgePackArchive.Manifest, manifest);
            foreach (var item in recipe.Overrides)
                using (var source = openBlob!(item.Promise))
                    WriteStream(archive, CfOverrideRoot + item.Target, source);
        }
        return buffer.ToArray();
    }

    /// <summary>The component roots as Prism components with the Minecraft root first, the order
    /// every root list expects. Prism resolves the auto-managed dependency components (LWJGL, the
    /// intermediary mapping) from the loader root itself, so only the roots are written.</summary>
    private static IEnumerable<PrismComponent> PrismComponents(
        IReadOnlyList<PackComponentRoot> roots)
    {
        var minecraft = roots.FirstOrDefault(root => root.Uid == MrpackArchive.MinecraftUid);
        if (minecraft is not null)
            yield return new PrismComponent(minecraft.Uid, minecraft.Version);
        foreach (var root in roots.Where(root => root.Uid != MrpackArchive.MinecraftUid))
            yield return new PrismComponent(root.Uid, root.Version);
    }

    /// <summary>The CurseForge <c>name-version</c> loader id for a component uid, the inverse of the
    /// import mapping. A loader with no CurseForge spelling (LiteLoader) cannot appear in a manifest,
    /// so the export refuses rather than write a manifest CurseForge cannot read.</summary>
    private static string CurseForgeLoaderId(string uid, string version)
    {
        var name = uid switch
        {
            "net.minecraftforge" => "forge",
            "net.fabricmc.fabric-loader" => "fabric",
            "org.quiltmc.quilt-loader" => "quilt",
            "net.neoforged" => "neoforge",
            _ => throw new PackResolutionException(
                $"Loader '{uid}' has no CurseForge manifest spelling, so this generation cannot be "
                + "exported to CurseForge. Export to mrpack or Prism instead."),
        };
        return name + "-" + version;
    }

    private static void WriteBytes(ZipArchive archive, string name, byte[] content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = Epoch;
        using var stream = entry.Open();
        stream.Write(content);
    }

    private static void WriteStream(ZipArchive archive, string name, Stream content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = Epoch;
        using var stream = entry.Open();
        content.CopyTo(stream);
    }

    /// <summary>The game-directory root a Prism export writes every file under; its own inspector
    /// accepts this and <c>minecraft/</c>, stripping the prefix back to the same target.</summary>
    private const string PrismGameRoot = ".minecraft/";

    /// <summary>The override root a CurseForge export writes under; its inspector strips exactly this
    /// prefix back to the confined target.</summary>
    private const string CfOverrideRoot = "overrides/";

    /// <summary>The fixed timestamp every exported entry carries: the earliest a ZIP can express, so
    /// the archive is a function of its content alone.</summary>
    private static readonly DateTimeOffset Epoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private const string IndexEntry = "modrinth.index.json";

    /// <summary>The canonical override root an export writes under; the inspector strips exactly this
    /// prefix back to the confined target, so a round trip lands on the same path.</summary>
    private const string OverrideRoot = "overrides/";

    private static ExportedFile File(PlannedPackDownload download)
    {
        var separator = download.Promise.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0)
            throw new PackResolutionException(
                $"Pack download '{download.Target}' has no algorithm-prefixed promise to publish.");
        return new ExportedFile(
            download.Target,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [download.Promise[..separator]] = download.Promise[(separator + 1)..],
            },
            [.. download.Mirrors.Select(mirror => mirror.AbsoluteUri)],
            download.ExactSize);
    }

    /// <summary>Turns the generation's component roots back into the dependency keys an mrpack
    /// declares, so an export is read back as the same roots. A root with no key would export an
    /// archive whose own reader reports it as unknown, which is a pack nobody can import.</summary>
    private static IReadOnlyDictionary<string, string> Dependencies(
        IReadOnlyList<PackComponentRoot> roots)
    {
        var dependencies = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots)
            dependencies[MrpackArchive.DependencyKey(root.Uid)
                ?? throw new PackResolutionException(
                    $"Component '{root.Uid}' has no mrpack dependency key, so the exported pack "
                    + "would not declare the root it was built from.")] = root.Version;
        return dependencies;
    }

    private static void ValidateIdentity(InspectedPack pack)
    {
        _ = Required(pack.Format, "format");
        _ = Required(pack.Name, "name");
        _ = Required(pack.Version, "version");
        _ = Required(pack.ProjectId, "project id");
        if (!KnownFormats.Contains(pack.Format))
            throw new PackResolutionException(
                $"Pack format '{pack.Format}' is not supported. Supported: "
                + string.Join(", ", KnownFormats) + ".");
    }

    private static IReadOnlyList<Uri> ValidateMirrors(IReadOnlyList<Uri> mirrors)
    {
        if (mirrors.Count == 0)
            throw new PackResolutionException("A download must have at least one mirror.");
        foreach (var mirror in mirrors)
        {
            if (!mirror.IsAbsoluteUri || mirror.Scheme != Uri.UriSchemeHttps
                || !string.IsNullOrEmpty(mirror.UserInfo))
                throw new PackResolutionException("Pack downloads require credential-free HTTPS URLs.");
        }
        return mirrors.Select(mirror => new Uri(mirror.AbsoluteUri)).ToArray();
    }

    private static long Positive(long size) => size > 0
        ? size
        : throw new PackResolutionException("Pack files require an exact positive size.");

    private static string Promise(IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var algorithm in new[] { "sha512", "sha256", "sha1" })
        {
            if (hashes.TryGetValue(algorithm, out var value) && ValidHex(value, algorithm))
                return algorithm + ":" + value.ToLowerInvariant();
        }
        throw new PackResolutionException("Pack files require a supported publisher hash.");
    }

    private static bool ValidHex(string value, string algorithm)
    {
        var expected = algorithm switch { "sha1" => 40, "sha256" => 64, _ => 128 };
        return value.Length == expected && value.All(Uri.IsHexDigit);
    }

    private static string Confined(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path)
            || path.StartsWith("pack-assets/", StringComparison.OrdinalIgnoreCase)
            || path.Contains('\\') || path.Split('/').Any(segment =>
                segment.Length == 0 || segment is "." or ".."))
            throw new PackResolutionException($"Pack path '{path}' is not confined.");
        return path;
    }

    private static void Claim(HashSet<string> targets, string target)
    {
        if (!targets.Add(target))
            throw new PackResolutionException($"Pack target collision '{target}'.");
    }

    /// <summary>Whose file an override target is: a person's own storage, which a pack may not
    /// enter without separate consent, or the publisher's, which a pack owns by definition. The
    /// planner and any surface explaining a refusal must agree, so the decision is made once,
    /// here.</summary>
    internal static PackOverrideCustody Custody(string target) =>
        UserOwnedPrefixes.Any(prefix => target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            ? PackOverrideCustody.UserOwned
            : PackOverrideCustody.PublisherOwned;

    private static string Required(string value, string field) =>
        !string.IsNullOrWhiteSpace(value) && !Path.IsPathRooted(value)
            ? value
            : throw new PackResolutionException($"Pack {field} is missing or invalid.");

    private sealed record CanonicalPack(
        string Format,
        string Name,
        string Version,
        string ProjectId,
        IReadOnlyList<PackComponentRoot> ComponentRoots,
        IReadOnlyList<CanonicalDownload> Downloads,
        IReadOnlyList<CanonicalOverride> Overrides);

    /// <summary>A download reduced to the fields that define the generation's identity. Its JSON is
    /// byte-identical to the shape <see cref="PlannedPackDownload"/> serialized before provider ids
    /// were added, so the generation hash is unchanged and pre-existing durable state stays valid.</summary>
    private sealed record CanonicalDownload(
        string Target,
        IReadOnlyList<Uri> Mirrors,
        string Promise,
        long ExactSize);

    /// <summary>An override reduced to the fields that define the generation's identity. It omits
    /// <see cref="PlannedPackOverride.ReplaceExisting"/> on purpose: whether the target already
    /// exists is a property of the instance being written, not of the pack, so it must not change
    /// which generation the same pack resolves to. A clean and a dirty instance importing the same
    /// archive therefore share one generation; the per-override consent flag stays on the recipe as
    /// metadata rather than identity.</summary>
    private sealed record CanonicalOverride(
        string ArchiveEntry,
        string Target,
        string Promise,
        long ExactSize,
        PackOverrideCustody Custody);

    /// <summary>The mrpack index an export writes, in the shape the format defines and this
    /// launcher's own inspector reads.</summary>
    private sealed record ExportedPack(
        int FormatVersion,
        string Game,
        string VersionId,
        string Name,
        IReadOnlyList<ExportedFile> Files,
        IReadOnlyDictionary<string, string> Dependencies);

    private sealed record ExportedFile(
        string Path,
        IReadOnlyDictionary<string, string> Hashes,
        IReadOnlyList<string> Downloads,
        long FileSize);

    /// <summary>The Prism <c>mmc-pack.json</c> an export writes, in the shape its own inspector
    /// reads (camelCase: <c>formatVersion</c>, <c>components[].uid/version</c>).</summary>
    private sealed record PrismIndex(int FormatVersion, IReadOnlyList<PrismComponent> Components);

    private sealed record PrismComponent(string Uid, string Version);

    /// <summary>The CurseForge <c>manifest.json</c> an export writes, in the shape its own inspector
    /// reads. camelCase turns <c>ProjectID</c>/<c>FileID</c> into <c>projectID</c>/<c>fileID</c>,
    /// which is exactly what the import reader binds.</summary>
    private sealed record CfExportManifest(
        CfExportMinecraft Minecraft,
        string ManifestType,
        int ManifestVersion,
        string Name,
        string Version,
        string Author,
        IReadOnlyList<CfExportFile> Files,
        string Overrides);

    private sealed record CfExportMinecraft(
        string Version,
        IReadOnlyList<CfExportModLoader> ModLoaders);

    private sealed record CfExportModLoader(string Id, bool Primary);

    private sealed record CfExportFile(int ProjectID, int FileID, bool Required);
}
