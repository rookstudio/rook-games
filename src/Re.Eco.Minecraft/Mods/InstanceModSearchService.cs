using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Abstractions.Providers;
using ReLib.Mods.Providers.Modrinth;

namespace Re.Eco.Minecraft.Mods;

/// <summary>Read-only mod discovery for one durable Minecraft instance, fanned out across every
/// configured provider. Modrinth always answers; CurseForge joins when a deployment configured its
/// key, and its catalogue is where most Forge and NeoForge content lives. A provider that fails is
/// skipped rather than failing the whole search, because discovery is a convenience — the governed
/// install path re-resolves each hit under digest authority regardless of which provider surfaced
/// it.</summary>
internal sealed class InstanceModSearchService(
    MinecraftInstanceResolver instances,
    IReadOnlyList<IModSearchProvider> providers)
{
    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string instanceId,
        string query,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var resolved = await instances.ResolveAsync(
            new EntityRef(MinecraftPlugin.Kind, instanceId),
            adoptLegacy: false,
            ct).ConfigureAwait(false);
        var loader = LoaderFacet(resolved.Instance);
        var version = resolved.Instance.GameVersion;

        var hits = new List<ModSearchHit>();
        foreach (var provider in providers)
        {
            try
            {
                hits.AddRange(await provider.SearchAsync(query, version, loader, ct)
                    .ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException
                and not ModSearchUnsupportedException)
            {
                // One unreachable or misbehaving provider must not blank the others: a person
                // searching from a Fabric instance still gets Modrinth results when CurseForge is
                // down. The install path proves every hit again, so a lossy discovery is safe.
            }
        }
        return hits;
    }

    /// <summary>The loader facet each provider filters discovery by. Every pinned loader maps to
    /// the token the providers understand; a vanilla instance is refused because a discovery hit
    /// carries no proof it runs without a loader.</summary>
    private static string LoaderFacet(MinecraftInstance instance)
    {
        if (instance.Loader is null)
            throw new ModSearchUnsupportedException(
                instance.Id,
                "Vanilla mod search is unsupported because provider results cannot prove Vanilla compatibility.");
        return instance.Loader.Uid switch
        {
            WellKnownUids.Fabric => "fabric",
            WellKnownUids.Quilt => "quilt",
            WellKnownUids.Forge => "forge",
            WellKnownUids.NeoForge => "neoforge",
            // Modrinth publishes no liteloader facet, so a LiteLoader search there legitimately
            // returns nothing while CurseForge answers; that honest emptiness is not a refusal.
            WellKnownUids.LiteLoader => "liteloader",
            var uid => throw new ModSearchUnsupportedException(
                instance.Id, $"Loader '{uid}' is unsupported for mod search."),
        };
    }
}

/// <summary>
/// Projects ReLib Modrinth discovery metadata without promising installability, exact size,
/// dependency closure, or download authority.
/// </summary>
internal sealed class ReLibModrinthSearchProvider : IModSearchProvider
{
    private readonly IModProvider _provider;

    public ReLibModrinthSearchProvider(ModrinthModProvider provider)
        : this((IModProvider)provider)
    {
    }

    internal ReLibModrinthSearchProvider(IModProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Source != ModSource.Modrinth)
            throw new ArgumentException("The search provider must be Modrinth.", nameof(provider));
        _provider = provider;
    }

    public string Provider => "modrinth";

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var results = await _provider.SearchAsync(
            query,
            mcVersion: minecraftVersion,
            loader: loader,
            ct: ct).ConfigureAwait(false);

        return results.Select(result => new ModSearchHit(
            Provider,
            result.ProjectId,
            result.Name,
            result.Description)).ToArray();
    }
}

internal sealed class ModSearchUnsupportedException(string instanceId, string reason)
    : InvalidOperationException($"Mod search for instance '{instanceId}' is unsupported. {reason}");
