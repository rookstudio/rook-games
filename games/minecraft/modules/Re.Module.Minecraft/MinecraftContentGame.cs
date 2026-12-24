using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's content capability over the existing mod desired state. It reads what an
/// instance requests and which exact artifact the active or pending lock resolved, searches the
/// same providers the mod command uses, plans a desired set through the pure planner, and applies a
/// consented set through the same mod adapter the <c>mod add</c> command exports.</summary>
internal sealed partial class MinecraftContentGame(
    MinecraftPlugin minecraft,
    ModProductPlugin? mods = null,
    KernelWorkspace? workspace = null)
    : IContentGame, IContentApply, IContentEdit, IContentConflictKindSource
{
    internal const string ConflictInvalidPackage = "invalid-package";
    internal const string ConflictMissingVersion = "missing-version";
    internal const string ConflictInstance = "instance";
    internal const string ConflictResolution = "resolution";
    internal const string ConflictMissing = "missing";
    internal const string ConflictIncompatible = "incompatible";
    internal const string ConflictCycle = "cycle";
    internal const string ConflictDuplicate = "duplicate";
    internal const string DependencyBadgeLabel = "Dependency";
    internal const string PackBadgeLabel = "Pack";
    internal const string DependencyManagedBy = "dependency";
    internal const string PackManagedBy = "pack";
    internal const string DependencyReadOnlyReason =
        "Managed by required dependency resolution: another enabled mod needs it, so enable or "
        + "disable the mods that require it instead.";
    internal const string PackReadOnlyReason =
        "Managed by the installed modpack: it changes when the pack is updated or removed, not by "
        + "editing this entry directly.";
    internal const string ShaderOptionsReadOnlyReason =
        "No Iris or OptiFine shader options file exists; launch the instance once with Iris or "
        + "OptiFine, then change the selected shader pack.";
    internal const string UnsafePackNameReadOnlyReason =
        "This pack's file name cannot be edited safely.";

    /// <summary>An automatic dependency cannot be toggled directly; the mods that require it own
    /// that decision, and the exact file stays in the resolved lock either way.</summary>
    private static readonly ContentBadge DependencyBadge = new(
        DependencyBadgeLabel,
        DependencyReadOnlyReason,
        ContentBadgeTone.Neutral);

    /// <summary>An entry owned by the installed modpack follows the pack generation, not a row
    /// toggle; updating or removing the pack is the only safe way to change it.</summary>
    private static readonly ContentBadge PackBadge = new(
        PackBadgeLabel,
        PackReadOnlyReason,
        ContentBadgeTone.Neutral);

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code this adapter emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKinds = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictInvalidPackage, ContentSortConflictKinds.Other),
            new(ConflictMissingVersion, ContentSortConflictKinds.Missing),
            new(ConflictInstance, ContentSortConflictKinds.MissingMaster),
            new(ConflictResolution, ContentSortConflictKinds.Other),
            new(ConflictMissing, ContentSortConflictKinds.Missing),
            new(ConflictIncompatible, ContentSortConflictKinds.Incompatible),
            new(ConflictCycle, ContentSortConflictKinds.Cycle),
            new(ConflictDuplicate, ContentSortConflictKinds.Duplicate),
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
            var resolvedPins = MergedPins(state);
            var entries = new List<ContentEntry>();
            var usedIds = new HashSet<string>(StringComparer.Ordinal);
            var requestedKeys = new HashSet<(string Provider, string ProjectId)>();
            foreach (var root in state.Requested)
            {
                requestedKeys.Add((root.Provider, root.ProjectId));
                resolvedPins.TryGetValue((root.Provider, root.ProjectId), out var pin);
                var id = $"{root.Provider}:{root.ProjectId}";
                if (!usedIds.Add(id))
                    continue;
                entries.Add(RootEntry(root, pin?.Artifact, id));
            }

            foreach (var pin in resolvedPins.Values
                .OrderBy(pin => $"{pin.Artifact.Provider}:{pin.Artifact.ProjectId}", StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var artifact = pin.Artifact;
                if (requestedKeys.Contains((artifact.Provider, artifact.ProjectId)))
                    continue;
                var id = $"{artifact.Provider}:{artifact.ProjectId}";
                if (usedIds.Add(id))
                    entries.Add(DependencyEntry(artifact, pin.Enabled, id));
            }

            var packState = await minecraft.PackRegistry()
                .GetAsync(instance.Id, ct)
                .ConfigureAwait(false);
            var activePack = ActivePackProvenance(instance, packState);
            if (instance.Pack is { } pack)
            {
                var id = $"{pack.Format}:{pack.ProjectId}:{pack.Version}";
                if (usedIds.Add(id))
                    entries.Add(PackEntry(pack, id));
            }

            var modTargets = resolvedPins.Values
                .Where(pin => pin.Enabled)
                .Select(pin => "mods/" + pin.Artifact.FileName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var packRecipe = packState?.Active ?? packState?.Pending;
            if (packRecipe is not null)
            {
                foreach (var entry in PackModEntries(packRecipe, activePack, usedIds, modTargets))
                    entries.Add(entry);
            }

            entries.AddRange(
                await ReadPackEntriesAsync(instance.Id, ct).ConfigureAwait(false));

            profiles.Add(new ContentProfile(
                GameId,
                instance.Id,
                instance.DisplayName,
                instance.GameVersion,
                entries
                    .OrderBy(entry => KindOrder(entry.Kind))
                    .ThenBy(entry => entry.Id, StringComparer.Ordinal)
                    .ToArray(),
                new ContentPolicy(
                    Install: ContentVersionPolicies.LatestCompatible,
                    Pack: ContentVersionPolicies.Exact,
                    ResolveDependencies: true,
                    CheckUpdates: true))
            {
                Sources = sources,
                Categories = ContentCategories(instance.Pack is not null, instance.Loader is not null),
                Conflicts = ProfileConflicts(entries),
            });
        }

        return profiles;
    }

    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        var kind = string.IsNullOrWhiteSpace(query.Kind)
            ? ContentKinds.Mod
            : query.Kind.Trim();
        if (string.IsNullOrWhiteSpace(query.InstanceId)
            || !string.Equals(kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var limit = Math.Clamp(query.Limit, 1, 100);
        var page = Math.Max(query.Page, 1);
        var text = string.IsNullOrWhiteSpace(query.Query) ? string.Empty : query.Query.Trim();
        try
        {
            var hits = await minecraft.CreateModSearch(minecraft.ActiveStore)
                .SearchAsync(
                    query.InstanceId!,
                    text,
                    string.IsNullOrWhiteSpace(query.Source) ? null : query.Source.Trim(),
                    limit,
                    page,
                    ct)
                .ConfigureAwait(false);
            return hits.Select(SearchPackage).ToArray();
        }
        catch (ModSearchUnsupportedException)
        {
            return [];
        }
    }

    private static ContentPackage SearchPackage(ModSearchHit hit)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provider"] = hit.Provider,
            ["projectId"] = hit.ProjectId,
        };
        AddDisplayFacts(
            facts,
            hit.Author,
            hit.Downloads,
            hit.Summary,
            hit.Provider,
            hit.ProjectId,
            hit.ProjectUrl);
        return new ContentPackage(
            $"{hit.Provider}:{hit.ProjectId}",
            hit.Title,
            ContentKinds.Mod,
            Source: hit.Provider,
            Summary: hit.Summary)
        {
            Facts = facts,
        };
    }

    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        var (roots, conflicts) = BuildRoots(request.Selections, request.Policy);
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

            var state = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
            if (AlreadyActive(state, roots))
            {
                return new ContentResolution(true, Closure(state.Active));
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
                Conflicts = ResolutionConflicts(exception, roots),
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
        if (AlreadyActive(current, roots))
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
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                applied.Error?.Message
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

        var packIds = request.EntryIds.Count(id => IsPackEntryId(id));
        if (packIds == request.EntryIds.Count)
            return await SetPackEnabledAsync(request, ct).ConfigureAwait(false);
        if (packIds != 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Toggle Minecraft mods and resourcepack:/shaderpack: entries in separate requests; "
                + "a mod edit cannot mix them.");
        }

        if (mods is null || !mods.Operations.CanApply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.EditUnsupported,
                "This Minecraft build has no mod reconciliation workflow to write enabled state.");
        }

        var before = await ProfileAsync(request.InstanceId, ct).ConfigureAwait(false);
        var byId = before.Entries
            .GroupBy(entry => entry.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var selectors = new List<(string Provider, string ProjectId)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in request.EntryIds)
        {
            if (!byId.TryGetValue(id, out var entry))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{id}' is not an installed Minecraft entry id; run 'rl content show "
                    + $"--instance {request.InstanceId}' for the ids this instance lists.");
            }

            if (!string.Equals(entry.Kind, ContentKinds.Mod, StringComparison.Ordinal))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.EditUnsupported,
                    $"'{id}' is a {entry.Kind} entry, not a requested mod that can be toggled here.");
            }

            if (string.Equals(
                    entry.Facts.GetValueOrDefault("editable"),
                    "false",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.EditUnsupported,
                    entry.Facts.GetValueOrDefault("readOnlyReason")
                    ?? entry.Badge?.Description
                    ?? $"'{id}' is managed by the game and cannot be toggled directly.");
            }

            if (!seen.Add(id))
                continue;
            if (!TrySplit(id, out var provider, out var projectId))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{id}' does not name a provider and a project.");
            }
            selectors.Add((provider, projectId));
        }

        ProductCommandResult result;
        try
        {
            result = await mods.Operations
                .SetEnabledAsync(
                    request.InstanceId,
                    selectors.Select(selector => $"{selector.Provider}:{selector.ProjectId}")
                        .ToArray(),
                    request.Enabled,
                    ct)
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
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                result.Error?.Message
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

        var (roots, conflicts) = BuildRoots(selections, policy);
        if (conflicts.Count != 0)
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage, conflicts[0].Message);
        return roots;
    }

    /// <summary>Validates and de-duplicates selections into requested roots. An identical repeated
    /// selection is collapsed; the same id with a different version or enablement is a conflict
    /// mapped to that id, so the caller can fix one row before any resolution or write.</summary>
    private static (List<RequestedModRoot> Roots, List<ContentConflict> Conflicts) BuildRoots(
        IReadOnlyList<ContentSelection> selections,
        string policy)
    {
        var exact = string.Equals(policy, ContentVersionPolicies.Exact, StringComparison.Ordinal);
        var roots = new List<RequestedModRoot>(selections.Count);
        var conflicts = new List<ContentConflict>();
        var seen = new Dictionary<
            (string Provider, string ProjectId),
            (string? Version, bool Enabled)>();
        foreach (var selection in selections)
        {
            if (!TrySplit(selection.PackageId, out var provider, out var projectId))
            {
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictInvalidPackage,
                    $"'{selection.PackageId}' does not name a provider and a project."));
                continue;
            }

            if (IsPackEntryId(selection.PackageId))
            {
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictInvalidPackage,
                    $"'{selection.PackageId}' names an installed resource or shader pack entry, "
                    + "not a mod selection; use the profile edit toggle for packs."));
                continue;
            }

            var version = string.IsNullOrWhiteSpace(selection.Version)
                ? null
                : selection.Version.Trim();
            if (exact && version is null)
            {
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictMissingVersion,
                    "An exact policy requires a version for every selection."));
                continue;
            }

            var key = (provider, projectId);
            if (seen.TryGetValue(key, out var prior))
            {
                if (prior.Enabled == selection.Enabled && prior.Version == version)
                    continue;
                conflicts.Add(ConflictKinds.Conflict(
                    selection.PackageId, ConflictDuplicate,
                    $"'{selection.PackageId}' is selected more than once with different versions or "
                    + "enablement; keep one selection."));
                continue;
            }

            seen[key] = (version, selection.Enabled);
            roots.Add(new RequestedModRoot(provider, projectId, selection.Enabled, version));
        }

        return (roots, conflicts);
    }

    /// <summary>Attributes a planner refusal to the requested ids involved, or to every selection
    /// when the refusal concerns a shared dependency or a pre-existing root the message names.</summary>
    private static IReadOnlyList<ContentConflict> ResolutionConflicts(
        ModResolutionException exception,
        IReadOnlyList<RequestedModRoot> roots)
    {
        var requested = roots
            .Select(root => $"{root.Provider}:{root.ProjectId}")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var requestedSet = requested.ToHashSet(StringComparer.Ordinal);
        var involved = exception.InvolvedIds
            .Where(requestedSet.Contains)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (involved.Length == 0)
            involved = requested;
        var code = exception.Kind switch
        {
            ModConflictKind.Missing => ConflictMissing,
            ModConflictKind.Incompatible => ConflictIncompatible,
            ModConflictKind.Cycle => ConflictCycle,
            ModConflictKind.Duplicate => ConflictDuplicate,
            _ => ConflictResolution,
        };
        return involved
            .OrderBy(id => id, StringComparer.Ordinal)
            .Select(id => ConflictKinds.Conflict(id, code, exception.Message))
            .ToArray();
    }

    /// <summary>True when the active generation already satisfies the merged desired roots at the
    /// requested pins and enablement and no newer pending revision awaits apply, so a consenting
    /// apply is a no-op that still returns the exact active closure.</summary>
    private static bool AlreadyActive(
        MinecraftModDesiredState current,
        IReadOnlyList<RequestedModRoot> roots)
    {
        if (current.Active is not { } active || current.Pending is not null)
            return false;
        var requestedKeys = current.Requested
            .Select(root => $"{root.Provider}:{root.ProjectId}")
            .ToHashSet(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            // A newly requested root must be recorded even when its artifact is already in the lock
            // as another root's required dependency.
            if (!requestedKeys.Contains($"{root.Provider}:{root.ProjectId}"))
                return false;
        }

        foreach (var root in MinecraftModRegistry.MergeRoots(current.Requested, roots))
        {
            var pin = active.Mods.FirstOrDefault(candidate =>
                string.Equals(candidate.Artifact.Provider, root.Provider, StringComparison.Ordinal)
                && string.Equals(
                    candidate.Artifact.ProjectId, root.ProjectId, StringComparison.Ordinal));
            if (!root.Enabled)
            {
                if (pin is not null && pin.Enabled)
                    return false;
                continue;
            }
            if (pin is null || !pin.Enabled)
                return false;
            if (!string.IsNullOrWhiteSpace(root.PinnedFileId)
                && !string.Equals(root.PinnedFileId, pin.Artifact.FileId, StringComparison.Ordinal)
                && !string.Equals(root.PinnedFileId, pin.Artifact.Version, StringComparison.Ordinal))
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
        var facts = ArtifactFacts(artifact);

        return new ContentPackage(
            CatalogId(artifact.Provider, artifact.ProjectId),
            DisplayName(artifact),
            ContentKinds.Mod,
            artifact.Version,
            artifact.Provider)
        {
            Dependencies = RequiredDependencies(artifact)
                .Select(id => new ContentPackageDependency(id, Required: true))
                .ToArray(),
            Facts = facts,
        };
    }

    private static ContentEntry RootEntry(RequestedModRoot root, ModArtifact? resolved, string id)
    {
        var facts = ArtifactFacts(resolved);
        facts["provider"] = root.Provider;
        facts["projectId"] = root.ProjectId;
        facts["catalogId"] = resolved is null
            ? CatalogId(root.Provider, root.ProjectId)
            : CatalogId(resolved.Provider, resolved.ProjectId);
        facts["editable"] = "true";
        return new ContentEntry(
            id,
            resolved is null ? root.ProjectId : DisplayName(resolved),
            ContentKinds.Mod,
            resolved?.Version,
            root.Provider,
            root.Enabled,
            root.PinnedFileId is not null)
        {
            Dependencies = RequiredDependencies(resolved),
            Facts = facts,
        };
    }

    private static ContentEntry DependencyEntry(ModArtifact artifact, bool enabled, string id)
    {
        var facts = ArtifactFacts(artifact);
        facts["catalogId"] = CatalogId(artifact.Provider, artifact.ProjectId);
        facts["editable"] = "false";
        facts["managedBy"] = DependencyManagedBy;
        facts["readOnlyReason"] = DependencyReadOnlyReason;
        return new ContentEntry(
            id,
            DisplayName(artifact),
            ContentKinds.Mod,
            artifact.Version,
            artifact.Provider,
            Enabled: enabled,
            Pinned: false)
        {
            Badge = DependencyBadge,
            Dependencies = RequiredDependencies(artifact),
            Facts = facts,
        };
    }

    /// <summary>Human-readable display name from metadata already in hand: a published project
    /// title, then a provider display name, then the artifact file name's stem over the opaque
    /// project id, never a second network lookup. The stable provider:project id, catalog id and
    /// facts still carry the project id for selection and comparison.</summary>
    private static string DisplayName(ModArtifact artifact)
    {
        if (!string.IsNullOrWhiteSpace(artifact.Title))
            return artifact.Title.Trim();
        if (!string.IsNullOrWhiteSpace(artifact.DisplayName))
            return artifact.DisplayName.Trim();
        var stem = System.IO.Path.GetFileNameWithoutExtension(artifact.FileName);
        return string.IsNullOrWhiteSpace(stem) ? artifact.ProjectId : stem;
    }

    private static Dictionary<string, string> ArtifactFacts(ModArtifact? artifact)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (artifact is null)
            return facts;
        facts["provider"] = artifact.Provider;
        facts["projectId"] = artifact.ProjectId;
        facts["fileId"] = artifact.FileId;
        facts["size"] = artifact.ExactSize.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        facts["provenance"] = artifact.ProvenanceUrl.ToString();
        if (Digest(artifact) is { } digest)
            facts["sha256"] = digest;
        if (!string.IsNullOrWhiteSpace(artifact.Author))
            facts["author"] = artifact.Author.Trim();
        if (artifact.Downloads is { } downloads && downloads >= 0)
            facts["downloads"] = downloads.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(artifact.Description))
            facts["description"] = artifact.Description.Trim();
        if (ModProjectUrls.Resolve(artifact.Provider, artifact.ProjectId, artifact.ProjectUrl)
            is { } projectUrl)
        {
            facts["projectUrl"] = projectUrl.AbsoluteUri;
        }
        return facts;
    }

    private static void AddDisplayFacts(
        Dictionary<string, string> facts,
        string? author,
        long? downloads,
        string? description,
        string? provider,
        string? projectId,
        string? projectUrl)
    {
        if (!string.IsNullOrWhiteSpace(author))
            facts["author"] = author.Trim();
        if (downloads is { } count && count >= 0)
            facts["downloads"] = count.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(description))
            facts["description"] = description.Trim();
        if (ModProjectUrls.Resolve(provider, projectId, projectUrl) is { } url)
            facts["projectUrl"] = url.AbsoluteUri;
    }

    private static string CatalogId(string provider, string projectId) =>
        $"{provider}:{projectId}";

    /// <summary>Exact required dependency ids from resolved publisher metadata, ordered and unique.
    /// A missing or incomplete metadata closure publishes no edges rather than inventing conflicts;
    /// an artifact the resolver validated always has a complete closure.</summary>
    private static string[] RequiredDependencies(ModArtifact? artifact) =>
        artifact is null || !artifact.DependencyClosureKnown
            ? []
            : artifact.Dependencies
                .Where(dependency => dependency.Relation == ModRelation.Required)
                .Select(dependency => $"{dependency.Provider}:{dependency.ProjectId}")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();

    /// <summary>An enabled entry whose required dependency is missing or disabled is a real,
    /// row-level conflict; entries without resolved metadata have no edges and no conflict.</summary>
    private static IReadOnlyList<ContentConflict> ProfileConflicts(
        IReadOnlyList<ContentEntry> entries)
    {
        var byId = new Dictionary<string, ContentEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
            byId.TryAdd(entry.Id, entry);
        var conflicts = new List<ContentConflict>();
        foreach (var entry in entries)
        {
            if (!entry.Enabled || entry.Dependencies.Count == 0)
                continue;
            foreach (var dependencyId in entry.Dependencies)
            {
                if (!byId.TryGetValue(dependencyId, out var dependency))
                {
                    conflicts.Add(new ContentConflict(
                        entry.Id,
                        ContentSortConflictKinds.Missing,
                        $"'{entry.Id}' requires '{dependencyId}', which is not installed."));
                }
                else if (!dependency.Enabled)
                {
                    conflicts.Add(new ContentConflict(
                        entry.Id,
                        ContentSortConflictKinds.Missing,
                        $"'{entry.Id}' requires '{dependencyId}', which is disabled."));
                }
            }
        }
        return conflicts;
    }

    private static Dictionary<(string Provider, string ProjectId), ModPin> MergedPins(
        MinecraftModDesiredState state)
    {
        var result = Pins(state.Active);
        foreach (var pair in Pins(state.Pending))
            result.TryAdd(pair.Key, pair.Value);
        return result;
    }

    private static Dictionary<(string Provider, string ProjectId), ModPin> Pins(
        ResolvedModLock? state)
    {
        var result = new Dictionary<(string, string), ModPin>();
        foreach (var pin in state?.Mods ?? [])
            result[(pin.Artifact.Provider, pin.Artifact.ProjectId)] = pin;
        return result;
    }

    private static string? Digest(ModArtifact artifact) =>
        artifact.Hashes
            .FirstOrDefault(pair => string.Equals(pair.Key, "sha256", StringComparison.OrdinalIgnoreCase))
            .Value;

    private IReadOnlyList<ContentCategory> ContentCategories(bool hasPack, bool hasLoader)
    {
        var needsLoader = hasLoader ? null : "Mod search requires an instance with a mod loader.";
        var modCatalogs = new ContentCatalog[]
        {
            new(
                ModSearchSources.Modrinth,
                ModSearchSources.ModrinthTitle, needsLoader),
            new(
                ModSearchSources.CurseForge,
                ModSearchSources.CurseForgeTitle,
                minecraft.CurseForgeSearchAvailable
                    ? needsLoader
                    : ModSearchSources.CurseForgeUnavailableReason),
        };
        var categories = new List<ContentCategory>
        {
            new(ContentKinds.Mod, "Mods", modCatalogs),
            new(ContentKinds.ResourcePack, "Resource packs", []),
            new(ContentKinds.ShaderPack, "Shaders", []),
        };
        if (hasPack)
            categories.Add(new ContentCategory(ContentKinds.Modpack, "Modpack", []));
        return categories;
    }

    private static int KindOrder(string kind)
    {
        if (string.Equals(kind, ContentKinds.Modpack, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (string.Equals(kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (string.Equals(kind, ContentKinds.ResourcePack, StringComparison.OrdinalIgnoreCase))
            return 2;
        if (string.Equals(kind, ContentKinds.ShaderPack, StringComparison.OrdinalIgnoreCase))
            return 3;
        return 4;
    }

    private static bool IsPackEntryId(string? id) =>
        id is not null
        && (id.StartsWith("resourcepack:", StringComparison.Ordinal)
            || id.StartsWith("shaderpack:", StringComparison.Ordinal));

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
