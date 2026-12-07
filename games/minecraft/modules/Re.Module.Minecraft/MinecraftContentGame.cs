using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's content capability over the existing mod desired state. It reads what an
/// instance requests and which exact artifact the active or pending lock resolved, searches the
/// same providers the mod command uses, and plans a desired set through the pure planner. It never
/// writes an instance: the mod and pack commands remain the only mutation paths.</summary>
internal sealed class MinecraftContentGame(MinecraftPlugin minecraft) : IContentGame
{
    public string GameId => MinecraftReadiness.EcosystemId;

    public async Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
        CancellationToken ct = default)
    {
        var instances = new MinecraftInstanceRegistry(minecraft.ActiveStore);
        var registry = minecraft.CreateModRegistry();
        var sources = Layout.Sources
            .Select(source => new ContentSource(source.Kind, source.Prefix, source.Purpose))
            .ToArray();
        var profiles = new List<ContentProfile>();
        foreach (var instance in await instances.ListAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var state = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
            var active = Artifacts(state.Active);
            var pending = Artifacts(state.Pending);
            var entries = new List<ContentEntry>();
            if (instance.Pack is { } pack)
            {
                entries.Add(new ContentEntry(
                    $"{pack.Format}:{pack.ProjectId}:{pack.VersionId}",
                    $"{pack.ProjectId} {pack.VersionId}",
                    ContentKinds.Modpack,
                    pack.VersionId,
                    pack.Format,
                    Enabled: true,
                    Pinned: true)
                {
                    Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["projectId"] = pack.ProjectId,
                        ["digest"] = pack.Digest,
                    },
                });
            }

            foreach (var root in state.Requested)
            {
                active.TryGetValue((root.Provider, root.ProjectId), out var artifact);
                pending.TryGetValue((root.Provider, root.ProjectId), out var pendingArtifact);
                var resolved = artifact ?? pendingArtifact;
                var facts = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["provider"] = root.Provider,
                    ["projectId"] = root.ProjectId,
                };
                if (resolved is not null)
                {
                    facts["fileId"] = resolved.FileId;
                    facts["size"] = resolved.ExactSize.ToString(
                        System.Globalization.CultureInfo.InvariantCulture);
                    if (Digest(resolved) is { } digest)
                        facts["sha256"] = digest;
                }

                entries.Add(new ContentEntry(
                    $"{root.Provider}:{root.ProjectId}",
                    root.ProjectId,
                    ContentKinds.Mod,
                    resolved?.Version,
                    root.Provider,
                    root.Enabled,
                    root.PinnedFileId is not null)
                {
                    Dependencies = resolved?.Dependencies
                        .Where(dependency => dependency.Relation == ModRelation.Required)
                        .Select(dependency => $"{dependency.Provider}:{dependency.ProjectId}")
                        .ToArray() ?? [],
                    Facts = facts,
                });
            }

            profiles.Add(new ContentProfile(
                GameId,
                instance.Id,
                instance.DisplayName,
                instance.GameVersion,
                entries
                    .OrderBy(entry => entry.Kind == ContentKinds.Modpack ? 0 : 1)
                    .ThenBy(entry => entry.Id, StringComparer.Ordinal)
                    .ToArray(),
                new ContentPolicy(
                    Install: ContentVersionPolicies.LatestCompatible,
                    Pack: ContentVersionPolicies.Exact,
                    ResolveDependencies: true,
                    CheckUpdates: true))
            {
                Sources = sources,
            });
        }

        return profiles;
    }

    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query.InstanceId)
            || string.IsNullOrWhiteSpace(query.Query)
            || (query.Kind is { } kind
                && !string.Equals(kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase)))
        {
            return [];
        }

        try
        {
            var hits = await minecraft.CreateModSearch(minecraft.ActiveStore)
                .SearchAsync(query.InstanceId!, query.Query, ct)
                .ConfigureAwait(false);
            return hits
                .Take(Math.Clamp(query.Limit, 1, 100))
                .Select(hit => new ContentPackage(
                    $"{hit.Provider}:{hit.ProjectId}",
                    hit.Title,
                    ContentKinds.Mod,
                    Source: hit.Provider,
                    Summary: hit.Summary)
                {
                    Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["provider"] = hit.Provider,
                        ["projectId"] = hit.ProjectId,
                    },
                })
                .ToArray();
        }
        catch (ModSearchUnsupportedException)
        {
            return [];
        }
    }

    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        var conflicts = new List<ContentConflict>();
        var roots = new List<RequestedModRoot>();
        foreach (var selection in request.Selections)
        {
            if (!TrySplit(selection.PackageId, out var provider, out var projectId))
            {
                conflicts.Add(new ContentConflict(
                    selection.PackageId, "invalid-package",
                    $"'{selection.PackageId}' does not name a provider and a project."));
                continue;
            }

            if (string.Equals(
                    request.Policy, ContentVersionPolicies.Exact, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(selection.Version))
            {
                conflicts.Add(new ContentConflict(
                    selection.PackageId, "missing-version",
                    "An exact policy requires a version for every selection."));
                continue;
            }

            roots.Add(new RequestedModRoot(
                provider, projectId, selection.Enabled, selection.Version));
        }

        if (conflicts.Count != 0)
        {
            return new ContentResolution(false, [])
            {
                Conflicts = conflicts,
            };
        }

        MinecraftInstance? instance;
        try
        {
            instance = await new MinecraftInstanceRegistry(minecraft.ActiveStore)
                .GetAsync(request.InstanceId, ct)
                .ConfigureAwait(false);
        }
        catch (MinecraftInstanceNotFoundException)
        {
            instance = null;
        }

        if (instance is null)
        {
            return new ContentResolution(false, [])
            {
                Conflicts =
                [
                    new ContentConflict(
                        request.InstanceId, "instance",
                        $"Minecraft has no instance '{request.InstanceId}'."),
                ],
            };
        }

        try
        {
            var registry = minecraft.CreateModRegistry();
            if (request.Selections.Count == 0)
            {
                var current = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
                var packages = (current.Active?.Mods ?? [])
                    .Where(mod => mod.Enabled)
                    .Select(mod => Package(mod.Artifact))
                    .OrderBy(package => package.Id, StringComparer.Ordinal)
                    .ToArray();
                return new ContentResolution(true, packages);
            }

            var pending = await registry.PlanAsync(instance.Id, roots, ct)
                .ConfigureAwait(false);
            var resolved = pending.Lock.Mods
                .Where(mod => mod.Enabled)
                .Select(mod => Package(mod.Artifact))
                .OrderBy(package => package.Id, StringComparer.Ordinal)
                .ToArray();
            return new ContentResolution(true, resolved);
        }
        catch (ModResolutionException exception)
        {
            return new ContentResolution(false, [])
            {
                Conflicts =
                [
                    new ContentConflict(
                        request.InstanceId, "resolution", exception.Message),
                ],
            };
        }
    }

    private static ContentPackage Package(ModArtifact artifact)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provider"] = artifact.Provider,
            ["projectId"] = artifact.ProjectId,
            ["fileId"] = artifact.FileId,
            ["size"] = artifact.ExactSize.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            ["provenance"] = artifact.ProvenanceUrl.ToString(),
        };
        if (Digest(artifact) is { } digest)
            facts["sha256"] = digest;

        return new ContentPackage(
            $"{artifact.Provider}:{artifact.ProjectId}",
            artifact.ProjectId,
            ContentKinds.Mod,
            artifact.Version,
            artifact.Provider)
        {
            Dependencies = artifact.Dependencies
                .Where(dependency => dependency.Relation == ModRelation.Required)
                .Select(dependency => new ContentPackageDependency(
                    $"{dependency.Provider}:{dependency.ProjectId}", Required: true))
                .ToArray(),
            Facts = facts,
        };
    }

    private static Dictionary<(string Provider, string ProjectId), ModArtifact> Artifacts(
        ResolvedModLock? state)
    {
        var result = new Dictionary<(string, string), ModArtifact>();
        foreach (var pin in state?.Mods ?? [])
            result[(pin.Artifact.Provider, pin.Artifact.ProjectId)] = pin.Artifact;
        return result;
    }

    private static string? Digest(ModArtifact artifact) =>
        artifact.Hashes
            .FirstOrDefault(pair => string.Equals(pair.Key, "sha256", StringComparison.OrdinalIgnoreCase))
            .Value;

    private static bool TrySplit(string value, out string provider, out string projectId)
    {
        var separator = value.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == value.Length - 1)
        {
            provider = string.Empty;
            projectId = string.Empty;
            return false;
        }

        provider = value[..separator];
        projectId = value[(separator + 1)..];
        return !string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(projectId);
    }
}
