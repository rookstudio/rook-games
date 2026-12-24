using System.Globalization;
using Re.Eco.Minecraft.Content;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>The installed resource-pack and shader-pack slice of Minecraft's content profile. It
/// reads the same confined pack directories and game-owned options files the resourcepack and
/// shaderpack commands use, and toggles them through those same services, so the profile and the
/// commands can never disagree about what is selected.</summary>
internal sealed partial class MinecraftContentGame
{
    private const string ResourcePackPrefix = "resourcepack:";
    private const string ShaderPackPrefix = "shaderpack:";
    private const string PackModIdPrefix = "pack:";
    private const string PackModSource = "pack";

    /// <summary>Lists one instance's installed resource packs and shader packs as content entries
    /// with stable <c>resourcepack:</c>/<c>shaderpack:</c> ids. The instance must exist; a missing
    /// instance is refused rather than reported as an empty pack set.</summary>
    private async Task<IReadOnlyList<ContentEntry>> ReadPackEntriesAsync(
        string instanceId,
        CancellationToken ct)
    {
        var (_, root) = await ResolvePackInstanceAsync(instanceId, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var shaderOptions = ShaderOptionsAvailable(root);
        var entries = new List<ContentEntry>();
        foreach (var pack in MinecraftContentPacks.List(root, ContentPackKind.Resource))
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(PackEntry(pack, shaderOptions));
        }
        foreach (var pack in MinecraftContentPacks.List(root, ContentPackKind.Shader))
        {
            ct.ThrowIfCancellationRequested();
            entries.Add(PackEntry(pack, shaderOptions));
        }
        return entries;
    }

    /// <summary>Enables or disables installed pack entries through the game's own pack selection
    /// semantics. Resource packs flip their <c>file/NAME</c> entry in <c>options.txt</c>; shader
    /// packs select (Iris/OptiFine) or disable shaders. Every requested id is validated before any
    /// write, an already-settled entry is skipped without rewriting its options file, and a
    /// request may name at most one shader pack to enable because the game selects only one.</summary>
    private async Task<ContentProfile> SetPackEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId))
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "A Minecraft pack edit needs an instance id.");
        if (!request.Confirmed)
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled Minecraft resource or shader packs writes the instance; "
                + "re-run with --yes.");
        if (request.EntryIds.Count == 0)
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one resourcepack: or shaderpack: entry id from the profile.");

        var (instance, root) = await ResolvePackInstanceAsync(request.InstanceId, ct)
            .ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var resources = MinecraftContentPacks.List(root, ContentPackKind.Resource)
            .ToDictionary(pack => pack.Name, StringComparer.Ordinal);
        var shaders = MinecraftContentPacks.List(root, ContentPackKind.Shader)
            .ToDictionary(pack => pack.Name, StringComparer.Ordinal);

        var resourceNames = new List<string>();
        var shaderNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in request.EntryIds)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    "A Minecraft pack entry id is empty; use an id from the profile.");
            if (!seen.Add(id))
                continue;
            if (TryPackName(id, ResourcePackPrefix, out var name))
            {
                if (!resources.ContainsKey(name) || !EditableName(name))
                    throw UnknownPack(id, instance.Id);
                resourceNames.Add(name);
            }
            else if (TryPackName(id, ShaderPackPrefix, out name))
            {
                if (!shaders.ContainsKey(name) || !EditableName(name))
                    throw UnknownPack(id, instance.Id);
                shaderNames.Add(name);
            }
            else
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{id}' is not a Minecraft resourcepack: or shaderpack: entry id; run "
                    + $"'rl content show --instance {instance.Id}' for the ids this instance lists.");
            }
        }

        if (request.Enabled && shaderNames.Count > 1)
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Minecraft selects one shader pack at a time; enable one shaderpack: id per request.");

        // Preflight shader availability before writing anything else, so a missing Iris/OptiFine
        // options file refuses the whole request instead of leaving a resource pack half-applied.
        var shaderWrites = request.Enabled
            ? shaderNames.Count == 1 && !shaders[shaderNames[0]].Enabled
            : shaderNames.Any(name => shaders[name].Enabled);
        if (shaderWrites && !ShaderOptionsAvailable(root))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "No Iris or OptiFine shader options file exists; launch the instance once with "
                + "Iris or OptiFine, then change the selected shader pack.");
        }

        try
        {
            foreach (var name in resourceNames)
            {
                ct.ThrowIfCancellationRequested();
                if (resources[name].Enabled == request.Enabled)
                    continue;
                MinecraftContentPacks.SetResourceEnabled(root, name, request.Enabled);
            }

            if (shaderWrites)
            {
                ct.ThrowIfCancellationRequested();
                if (request.Enabled)
                    MinecraftContentPacks.SelectShader(root, shaderNames[0]);
                else
                    MinecraftContentPacks.DisableShader(root);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException
            and not ContentCapabilityException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var after = await ProfileAsync(instance.Id, ct).ConfigureAwait(false);
        return after with { Edit = Edits };
    }

    private async Task<(MinecraftInstance Instance, string Root)> ResolvePackInstanceAsync(
        string instanceId,
        CancellationToken ct)
    {
        MinecraftInstance? instance;
        try
        {
            instance = await new MinecraftInstanceRegistry(minecraft.ActiveStore)
                .GetAsync(instanceId, ct)
                .ConfigureAwait(false);
        }
        catch (MinecraftInstanceNotFoundException)
        {
            instance = null;
        }

        if (instance is null)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Minecraft has no instance '{instanceId}'.");
        }

        var world = workspace?.World ?? throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "This Minecraft build has no kernel workspace to read pack files.");
        string root;
        try
        {
            root = PathSafety.CombineWithin(world, instance.StorageRoot);
        }
        catch (PathSafetyException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }
        return (instance, root);
    }

    /// <summary>The installed modpack as one noneditable content row carrying its recorded display
    /// name, exact version, digest and pack ownership badge.</summary>
    private static ContentEntry PackEntry(MinecraftPackProvenance pack, string id)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["projectId"] = pack.ProjectId,
            ["editable"] = "false",
            ["managedBy"] = PackManagedBy,
            ["readOnlyReason"] = PackReadOnlyReason,
            ["digest"] = pack.Digest,
        };
        var format = pack.Format.Trim().ToLowerInvariant();
        string? provider = null;
        if (format == ModSearchSources.Modrinth)
        {
            provider = ModSearchSources.Modrinth;
        }
        else if (format == ModSearchSources.CurseForge
            && int.TryParse(
                pack.ProjectId,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var projectNumber)
            && projectNumber > 0)
        {
            provider = ModSearchSources.CurseForge;
        }
        if (provider is not null)
        {
            facts["provider"] = provider;
            facts["catalogId"] = CatalogId(provider, pack.ProjectId);
            if (provider == ModSearchSources.Modrinth
                && ModProjectUrls.Modrinth(pack.ProjectId) is { } projectUrl)
            {
                facts["projectUrl"] = projectUrl.AbsoluteUri;
            }
        }
        var name = string.IsNullOrWhiteSpace(pack.Name) ? null : pack.Name.Trim();
        if (name is not null)
            facts["name"] = name;
        return new ContentEntry(
            id,
            name ?? pack.ProjectId,
            ContentKinds.Modpack,
            pack.Version,
            pack.Format,
            Enabled: true,
            Pinned: true)
        {
            Badge = PackBadge,
            Facts = facts,
        };
    }

    private static PackProvenance? ActivePackProvenance(
        MinecraftInstance instance,
        MinecraftPackDesiredState? state)
    {
        if (instance.Pack is { } pack)
            return new PackProvenance(
                pack.Format, pack.ProjectId, pack.Version, pack.Digest, pack.Name);
        return state?.ActiveEntry?.Provenance ?? state?.PendingEntry?.Provenance;
    }

    /// <summary>Projects the active pack's downloads under <c>mods/</c> as noneditable Pack-owned
    /// entries. A file the mod generation already owns stays one row (the generation wins, matching
    /// deployment precedence), and ids are checked against every row already listed.</summary>
    private static IEnumerable<ContentEntry> PackModEntries(
        PackGenerationRecipe recipe,
        PackProvenance? pack,
        ISet<string> usedIds,
        IReadOnlySet<string> modTargets)
    {
        foreach (var download in recipe.Downloads)
        {
            var target = download.Target.Replace('\\', '/').TrimStart('/');
            if (!target.StartsWith("mods/", StringComparison.Ordinal)
                || target.Length <= "mods/".Length)
            {
                continue;
            }
            var fileName = Path.GetFileName(target);
            if (string.IsNullOrWhiteSpace(fileName) || modTargets.Contains(target))
                continue;
            var id = PackModIdPrefix + target;
            if (!usedIds.Add(id))
                continue;

            var facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["editable"] = "false",
                ["managedBy"] = PackManagedBy,
                ["readOnlyReason"] = PackReadOnlyReason,
                ["target"] = target,
                ["size"] = download.ExactSize.ToString(CultureInfo.InvariantCulture),
                ["digest"] = download.Promise,
            };
            if (download.ProviderProjectId is { Length: > 0 } providerProjectId
                && !string.IsNullOrWhiteSpace(providerProjectId))
            {
                facts["provider"] = ModSearchSources.CurseForge;
                facts["projectId"] = providerProjectId;
                facts["catalogId"] = CatalogId(
                    ModSearchSources.CurseForge, providerProjectId);
            }
            else if (ModrinthProject(download.Mirrors) is { } project && ModProjectUrls.Modrinth(project) is { } page)
            {
                facts["provider"] = ModSearchSources.Modrinth;
                facts["projectId"] = project;
                facts["catalogId"] = CatalogId(ModSearchSources.Modrinth, project);
                facts["projectUrl"] = page.AbsoluteUri;
            }
            if (!string.IsNullOrWhiteSpace(download.ProviderVersionId))
                facts["fileId"] = download.ProviderVersionId;
            if (download.Promise.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                facts["sha256"] = download.Promise["sha256:".Length..];
            if (pack is not null)
            {
                facts["packFormat"] = pack.Format;
                facts["packProjectId"] = pack.ProjectId;
                if (!string.IsNullOrWhiteSpace(pack.Name))
                    facts["packName"] = pack.Name.Trim();
            }

            yield return new ContentEntry(
                id,
                Path.GetFileNameWithoutExtension(fileName),
                ContentKinds.Mod,
                string.IsNullOrWhiteSpace(download.ProviderVersionId)
                    ? null
                    : download.ProviderVersionId,
                PackModSource,
                Enabled: true,
                Pinned: false)
            {
                Badge = PackBadge,
                Facts = facts,
            };
        }
    }

    // A .mrpack records mirrors, not project ids. Use only unambiguous Modrinth CDN
    // coordinates for display and catalog matching; never infer an id from a jar name.
    private static string? ModrinthProject(IReadOnlyList<Uri> mirrors)
    {
        string? project = null;
        foreach (var uri in mirrors)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "cdn.modrinth.com"
                || !uri.IsDefaultPort || uri.UserInfo.Length != 0
                || uri.AbsolutePath.Split('/') is not ["", "data", var id, "versions", { Length: > 0 }, { Length: > 0 }]
                || id.Length == 0 || !id.All(char.IsAsciiLetterOrDigit)) continue;
            if (project is not null && project != id) return null;
            project = id;
        }
        return project;
    }

    private static ContentEntry PackEntry(MinecraftContentPack pack, bool shaderOptions)
    {
        var isResource = pack.Kind == ContentPackKind.Resource;
        var prefix = isResource ? ResourcePackPrefix : ShaderPackPrefix;
        var kind = isResource ? ContentKinds.ResourcePack : ContentKinds.ShaderPack;
        var editableName = EditableName(pack.Name);
        var editable = editableName && (isResource || shaderOptions);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["name"] = pack.Name,
            ["size"] = pack.SizeBytes.ToString(CultureInfo.InvariantCulture),
            ["editable"] = editable ? "true" : "false",
        };
        if (!editable)
        {
            facts["readOnlyReason"] = !editableName
                ? UnsafePackNameReadOnlyReason
                : ShaderOptionsReadOnlyReason;
        }
        if (pack.PackFormat is { } format)
            facts["packFormat"] = format.ToString(CultureInfo.InvariantCulture);
        if (pack.Description is not null)
            facts["description"] = pack.Description;
        if (pack.Error is not null)
            facts["error"] = pack.Error;

        return new ContentEntry(
            prefix + pack.Name,
            pack.Name,
            kind,
            Version: null,
            Source: "local",
            Enabled: pack.Enabled,
            Pinned: false)
        {
            Facts = facts,
        };
    }

    private static bool EditableName(string name) => PathSafety.TryFileStem(name, 255, out _);

    private static bool TryPackName(string id, string prefix, out string name)
    {
        if (!id.StartsWith(prefix, StringComparison.Ordinal))
        {
            name = string.Empty;
            return false;
        }
        name = id[prefix.Length..];
        return !string.IsNullOrWhiteSpace(name);
    }

    private static ContentCapabilityException UnknownPack(string id, string instanceId) => new(
        ContentErrorCodes.InvalidPackage,
        $"'{id}' is not an installed Minecraft pack entry id; run 'rl content show "
        + $"--instance {instanceId}' for the ids this instance lists.");

    private static bool ShaderOptionsAvailable(string root) =>
        File.Exists(Path.Combine(root, "config", "iris.properties"))
        || File.Exists(Path.Combine(root, "optionsshaders.txt"));
}
