using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's local content surface: the <c>.smod</c> files and mod folders an instance
/// already holds, with the manifest id, version, dependencies and the real switch state from
/// <c>sunrise-mods.txt</c>. Listing and toggling never reach the network; the registry-backed
/// catalog, plan and apply surfaces are not wired here because their signed index and publisher
/// pinning have no verifier yet.</summary>
internal sealed class SunriseContentGame(SunriseState state) : IContentGame, IContentEdit
{
    private static readonly ContentPolicy Policy = new(
        Install: ContentVersionPolicies.Exact,
        Pack: ContentVersionPolicies.Exact,
        ResolveDependencies: false,
        CheckUpdates: false);

    /// <inheritdoc />
    public string GameId => SunriseGameStatus.EcosystemId;

    /// <inheritdoc />
    public ContentEditView Edits => new(Enabled: true);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
        CancellationToken ct = default)
    {
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        return instances.Select(Profile).ToArray();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        // The catalog is the signed Sunrise registry. Reading it without a verifier would make an
        // unauthenticated list look trustworthy, so this adapter returns no results.
        return Task.FromResult<IReadOnlyList<ContentPackage>>([]);
    }

    /// <inheritdoc />
    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        if (!SunriseTargets.TryFind(instances, request.InstanceId, out _))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Sunrise has no instance '{request.InstanceId}'.");
        }

        if (request.Selections.Count == 0)
            return new ContentResolution(true, []);

        return new ContentResolution(false, [])
        {
            Conflicts = request.Selections
                .Select(selection => new ContentConflict(
                    selection.PackageId,
                    "unsupported",
                    "Sunrise's registry resolution needs its signed index and publisher pinning, "
                    + "which this launcher does not implement. Installed content can still be "
                    + "listed and switched."))
                .ToArray(),
        };
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing the Sunrise mod list writes sunrise-mods.txt; re-run with confirmation.");
        }
        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Name at least one installed mod id to switch.");
        }

        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        if (!SunriseTargets.TryFind(instances, request.InstanceId, out var instance))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"Sunrise has no instance '{request.InstanceId}'.");
        }

        var mods = SunriseMods.Read(instance.Home);
        foreach (var id in request.EntryIds)
        {
            var mod = mods.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.Ordinal));
            if (mod is null)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"Sunrise instance '{instance.Id}' has no installed mod '{id}'.");
            }
            if (!mod.ManifestRead)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.EditUnsupported,
                    $"'{mod.File}' has no readable sunrise-mod.toml, so it has no id to switch.");
            }
        }

        await SunriseMods.WriteEnabledAsync(instance.Home, request.EntryIds, request.Enabled, ct)
            .ConfigureAwait(false);
        return Profile(instance);
    }

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request, CancellationToken ct = default) =>
        throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "Sunrise has no content load order a launcher can write; it applies "
            + "sunrise-mods.txt and manifest dependency order.");

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request, CancellationToken ct = default) =>
        throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "Sunrise computes its own dependency order when it loads; no launcher-written order "
            + "exists.");

    private ContentProfile Profile(SunriseLocalInstance instance)
    {
        var mods = SunriseMods.Read(instance.Home);
        return new ContentProfile(
            GameId,
            instance.Id,
            instance.Name,
            null,
            mods.Select(Entry).ToArray(),
            Policy);
    }

    private static ContentEntry Entry(SunriseLocalMod mod)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["file"] = mod.File,
            ["source"] = mod.Source,
            ["defaultEnabled"] = mod.DefaultEnabled ? "true" : "false",
        };
        if (mod.Side is { Length: > 0 } side)
            facts["side"] = side;
        if (!mod.ManifestRead)
            facts["manifest"] = "unreadable";

        return new ContentEntry(
            mod.Id,
            mod.Name,
            ContentKinds.Mod,
            mod.Version,
            mod.Source,
            mod.Enabled,
            Pinned: false)
        {
            Dependencies = mod.Dependencies,
            Facts = facts,
        };
    }
}
