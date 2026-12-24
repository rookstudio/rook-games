using System.Net.Http.Json;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Abstractions.Providers;
using Re.Eco.Minecraft.Packs;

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
    /// <summary>The legacy fan-out search, used by the existing mod search command: every
    /// configured provider answers its first page and one unreachable provider is skipped.</summary>
    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string instanceId,
        string query,
        CancellationToken ct = default)
    {
        var (instance, loader) = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await SearchProvidersAsync(
                providers,
                query ?? string.Empty,
                instance.GameVersion,
                loader,
                limit: 20,
                offset: 0,
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>One bounded page from one catalog source. A null or blank source selects this
    /// build's default source (Modrinth); a source this build cannot reach — an unknown token or
    /// CurseForge without a deployment key — returns no hits rather than sending an unauthenticated
    /// request or failing the whole search.</summary>
    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string instanceId,
        string query,
        string? source,
        int limit,
        int page,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        page = Math.Max(page, 1);
        var (instance, loader) = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var normalized = ModSearchSources.Normalize(source);
        var selected = normalized is null
            ? providers.FirstOrDefault()
            : providers.FirstOrDefault(provider => string.Equals(
                provider.Provider,
                normalized,
                StringComparison.OrdinalIgnoreCase));
        if (selected is null)
            return [];

        var offset = (long)(page - 1) * limit;
        if (offset > int.MaxValue)
            return [];

        // A single-source search has no fallback. Surface outages instead of an empty page.
        return await selected.SearchAsync(query, instance.GameVersion, loader,
            limit, (int)offset, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ModSearchHit>> SearchProvidersAsync(
        IReadOnlyList<IModSearchProvider> selected,
        string query,
        string minecraftVersion,
        string loader,
        int limit,
        int offset,
        CancellationToken ct)
    {
        var hits = new List<ModSearchHit>();
        foreach (var provider in selected)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                hits.AddRange(await provider.SearchAsync(
                        query, minecraftVersion, loader, limit, offset, ct)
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

    private async Task<(MinecraftInstance Instance, string Loader)> ResolveAsync(
        string instanceId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var resolved = await instances.ResolveAsync(
            new EntityRef(MinecraftPlugin.Kind, instanceId),
            adoptLegacy: false,
            ct).ConfigureAwait(false);
        return (resolved.Instance, LoaderFacet(resolved.Instance));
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
    private readonly HttpClient _http;

    internal ReLibModrinthSearchProvider(IModProvider provider, HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (provider.Source != ModSource.Modrinth)
            throw new ArgumentException("The search provider must be Modrinth.", nameof(provider));
        _provider = provider;
        _http = http;
    }

    public string Provider => ModSearchSources.Modrinth;

    public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        SearchAsync(query, minecraftVersion, loader, limit: 20, offset: 0, ct);

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        int limit,
        int offset,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // ReLib treats blank search as "do nothing". The catalog instead needs the
        // downloads ranking, constrained to mods for this exact instance.
        if (string.IsNullOrWhiteSpace(query))
        {
            var url = ModrinthSearchResponse.Url("mod", "", Math.Clamp(limit, 1, 100), offset, minecraftVersion, loader);
            var page = await _http.GetFromJsonAsync<ModrinthSearchResponse>(url, ct).ConfigureAwait(false);
            return (page?.Hits ?? []).Where(hit => !string.IsNullOrWhiteSpace(hit.ProjectId))
                .Select(hit => new ModSearchHit(Provider, hit.ProjectId!, hit.Title ?? hit.Slug ?? hit.ProjectId!,
                    hit.Description ?? string.Empty)
                {
                    Author = hit.Author, Downloads = hit.Downloads,
                    ProjectUrl = ModProjectUrls.Modrinth(hit.ProjectId!)?.AbsoluteUri,
                }).ToArray();
        }
        var results = await _provider.SearchAsync(
            query,
            limit: Math.Clamp(limit, 1, 100),
            offset: Math.Max(offset, 0),
            mcVersion: minecraftVersion,
            loader: loader,
            ct: ct).ConfigureAwait(false);

        return results.Select(result => new ModSearchHit(
            Provider,
            result.ProjectId,
            result.Name,
            result.Description)
        {
            Author = string.IsNullOrWhiteSpace(result.Author) ? null : result.Author.Trim(),
            Downloads = result.Downloads >= 0 ? result.Downloads : null,
            ProjectUrl = ModProjectUrls.Modrinth(result.ProjectId)?.AbsoluteUri,
        }).ToArray();
    }
}

internal sealed class ModSearchUnsupportedException(string instanceId, string reason)
    : InvalidOperationException($"Mod search for instance '{instanceId}' is unsupported. {reason}");
