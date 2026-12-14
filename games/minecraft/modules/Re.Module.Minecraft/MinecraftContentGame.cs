using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's content capability over the existing mod desired state. It reads what an
/// instance requests and which exact artifact the active or pending lock resolved, searches the
/// same providers the mod command uses, plans a desired set through the pure planner, and applies a
/// consented set through the same mod adapter the <c>mod add</c> command exports.</summary>
internal sealed class MinecraftContentGame(
    MinecraftPlugin minecraft,
    ModProductPlugin? mods = null)
    : IContentGame, IContentApply, IContentEdit, IContentConflictKindSource
{
    internal const string ConflictInvalidPackage = "invalid-package";
    internal const string ConflictMissingVersion = "missing-version";
    internal const string ConflictInstance = "instance";
    internal const string ConflictResolution = "resolution";

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code this adapter emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKinds = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictInvalidPackage, ContentSortConflictKinds.Other),
            new(ConflictMissingVersion, ContentSortConflictKinds.Missing),
            new(ConflictInstance, ContentSortConflictKinds.MissingMaster),
            new(ConflictResolution, ContentSortConflictKinds.Other),
        });

    public string GameId => MinecraftReadiness.EcosystemId;

    /// <inheritdoc />
    public ContentConflictKindMap ConflictKindMap => ConflictKinds;

    /// <inheritdoc />
    public ContentEditView Edits => new(Enabled: true);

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
                    $"{pack.Format}:{pack.ProjectId}:{pack.Version}",
                    $"{pack.ProjectId} {pack.Version}",
                    ContentKinds.Modpack,
                    pack.Version,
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
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictInvalidPackage,
                    $"'{selection.PackageId}' does not name a provider and a project."));
                continue;
            }

            if (string.Equals(
                    request.Policy, ContentVersionPolicies.Exact, StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(selection.Version))
            {
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictMissingVersion,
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
                    ConflictKinds.Conflict(
                        request.InstanceId, ConflictInstance,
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
                    ConflictKinds.Conflict(
                        request.InstanceId, ConflictResolution, exception.Message),
                ],
            };
        }
    }

    /// <inheritdoc />
    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Minecraft apply needs an instance id.");
        }

        var roots = Selectors(request.Selections, request.Policy);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Installing Minecraft mods writes the instance; re-run with --yes.");
        }

        if (!request.AllowDownload)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.DownloadNotAllowed,
                "Installing Minecraft mods needs network access; re-run with --allow-download.");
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
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Minecraft has no instance '{request.InstanceId}'.");
        }

        var registry = minecraft.CreateModRegistry(minecraft.ActiveStore);
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Resolve));
        var current = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (AlreadyActive(current.Active, roots))
        {
            var existing = Closure(current.Active);
            progress?.Report(new ContentApplyProgress(
                ContentApplyStages.Verify, existing.Length, existing.Length));
            progress?.Report(new ContentApplyProgress(
                ContentApplyStages.Complete, existing.Length, existing.Length, 1));
            return Applied(instance.Id, existing);
        }

        if (mods is null || !mods.Operations.CanApply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoApply,
                "This Minecraft build has no reconciliation workflow to apply mods.");
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Download));
        ProductCommandResult applied;
        try
        {
            applied = await mods.Operations
                .ApplySelectionsAsync(instance.Id, roots, ct)
                .ConfigureAwait(false);
        }
        catch (MinecraftInstanceNotFoundException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Minecraft has no instance '{request.InstanceId}'.");
        }
        catch (ModResolutionException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        if (!applied.Succeeded)
        {
            var error = applied.Fields.FirstOrDefault(field => field.Label == "Error");
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                applied.Error?.Message
                ?? error.Value
                ?? "Minecraft could not apply the requested content.");
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Write));
        var active = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
        if (active.Active is null)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "Minecraft did not activate a mod generation for this apply.");
        }

        var packages = Closure(active.Active);
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Verify, packages.Length, packages.Length));
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Complete, packages.Length, packages.Length, 1));
        return Applied(instance.Id, packages);
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Minecraft content edit needs an instance id.");
        }

        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled Minecraft mods writes the instance; re-run with --yes.");
        }

        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one provider:project entry id from the profile.");
        }

        if (mods is null || !mods.Operations.CanApply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.EditUnsupported,
                "This Minecraft build has no mod reconciliation workflow to write enabled state.");
        }

        var before = await ProfileAsync(request.InstanceId, ct).ConfigureAwait(false);
        var known = before.Entries
            .Where(entry => string.Equals(entry.Kind, ContentKinds.Mod, StringComparison.Ordinal))
            .Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var id in request.EntryIds)
        {
            if (!known.Contains(id))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{id}' is not an installed Minecraft entry id; run 'rl content show "
                    + $"--instance {request.InstanceId}' for the ids this instance lists.");
            }
        }

        ProductCommandResult result;
        try
        {
            result = await mods.Operations
                .SetEnabledAsync(request.InstanceId, request.EntryIds, request.Enabled, ct)
                .ConfigureAwait(false);
        }
        catch (MinecraftInstanceNotFoundException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Minecraft has no instance '{request.InstanceId}'.");
        }
        catch (ModResolutionException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        if (!result.Succeeded)
        {
            var field = result.Fields.FirstOrDefault(item => item.Label == "Error");
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                result.Error?.Message
                ?? field.Value
                ?? "Minecraft could not change the enabled mods.");
        }

        var after = await ProfileAsync(request.InstanceId, ct).ConfigureAwait(false);
        return after with { Edit = Edits };
    }

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default) =>
        throw Unsupported("order", "Minecraft has no load order: its mods are an unordered set.");

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default) =>
        throw Unsupported("sort", "Minecraft has no game-owned load order to compute.");

    private static ContentCapabilityException Unsupported(string verb, string detail) =>
        new(ContentErrorCodes.EditUnsupported,
            $"Minecraft does not let the launcher {verb} its content. {detail}");

    private async Task<ContentProfile> ProfileAsync(string instanceId, CancellationToken ct)
    {
        var profiles = await ListProfilesAsync(ct).ConfigureAwait(false);
        return profiles.FirstOrDefault(profile =>
                string.Equals(profile.InstanceId, instanceId, StringComparison.Ordinal))
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Minecraft has no instance '{instanceId}'.");
    }

    /// <summary>The same continuation command in both shapes a consumer may read: the legacy prose
    /// string and the typed route a surface can dispatch without parsing it.</summary>
    private static ContentApplyResult Applied(string instanceId, ContentPackage[] packages)
    {
        var next = new LauncherNextCommand("minecraft mod list", [instanceId]);
        return new ContentApplyResult(true, packages, [], next.ToCommandLine())
        {
            NextCommand = next,
        };
    }

    private static IReadOnlyList<RequestedModRoot> Selectors(
        IReadOnlyList<ContentSelection> selections,
        string policy)
    {
        if (selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one provider:project selection.");
        }

        var exact = string.Equals(policy, ContentVersionPolicies.Exact, StringComparison.Ordinal);
        var roots = new List<RequestedModRoot>(selections.Count);
        foreach (var selection in selections)
        {
            if (!TrySplit(selection.PackageId, out var provider, out var projectId))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{selection.PackageId}' does not name a provider and a project.");
            }

            if (exact && string.IsNullOrWhiteSpace(selection.Version))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    "An exact policy requires a version for every selection.");
            }

            roots.Add(new RequestedModRoot(
                provider, projectId, selection.Enabled, selection.Version));
        }

        return roots;
    }

    /// <summary>True when the active lock already contains every selected root at the requested
    /// pin and enablement, so a consenting apply is a no-op that still returns the exact closure.</summary>
    private static bool AlreadyActive(
        ResolvedModLock? active,
        IReadOnlyList<RequestedModRoot> roots)
    {
        if (active is null)
            return false;
        foreach (var root in roots)
        {
            var pin = active.Mods.FirstOrDefault(candidate =>
                string.Equals(candidate.Artifact.Provider, root.Provider, StringComparison.Ordinal)
                && string.Equals(
                    candidate.Artifact.ProjectId, root.ProjectId, StringComparison.Ordinal));
            if (pin is null || pin.Enabled != root.Enabled)
                return false;
            if (!string.IsNullOrWhiteSpace(root.PinnedFileId)
                && !string.Equals(root.PinnedFileId, pin.Artifact.FileId, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static ContentPackage[] Closure(ResolvedModLock? state) =>
        (state?.Mods ?? [])
            .Where(pin => pin.Enabled)
            .Select(pin => Package(pin.Artifact))
            .OrderBy(package => package.Id, StringComparer.Ordinal)
            .ToArray();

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
