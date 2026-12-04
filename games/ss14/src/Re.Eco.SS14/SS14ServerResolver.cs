using System.Net.Http.Json;
using System.Text.Json;

namespace Re.Eco.SS14;

/// <summary>Resolves a server address to the merged metadata a card and a launch need. The direct
/// <c>/info</c> endpoint is authoritative; a hub's status proxy fills live player data, and the
/// last hub snapshot is the labeled fallback when the server itself is unreachable.</summary>
public sealed class SS14ServerResolver(HttpClient http, SS14HubClient hubs)
{
    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly SS14HubClient _hubs = hubs ?? throw new ArgumentNullException(nameof(hubs));

    /// <summary>Reads one server's full metadata. Returns null only when neither the server nor a
    /// supplied hub can answer.</summary>
    public async Task<SS14ServerInfo?> ResolveAsync(
        SS14Address address,
        SS14Hub? hub = null,
        CancellationToken ct = default)
    {
        var infoTask = FetchInfoAsync(address, ct);
        var statusTask = FetchStatusAsync(address, ct);
        await Task.WhenAll(infoTask, statusTask).ConfigureAwait(false);
        var info = await infoTask.ConfigureAwait(false);
        var status = await statusTask.ConfigureAwait(false);
        var source = info is null ? "hub" : "direct";
        if (info is null && hub is not null)
        {
            info = await _hubs.InfoAsync(hub, address.Value, ct).ConfigureAwait(false);
            source = "hub";
        }
        if (info is null)
            return null;

        info = info with { Address = address.Value, Source = source };
        if (status is not null)
            info = MergeStatus(info, status);
        info = InferBuildUrls(info, address);
        return info;
    }

    /// <summary>Projects a hub list entry into a view without a per-server request.</summary>
    public static SS14ServerView FromHubEntry(
        string hubId,
        SS14HubEntry entry,
        IReadOnlyDictionary<string, DateTimeOffset>? history = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = entry.Address ?? string.Empty;
        var address = SS14Uris.TryParse(text, out var parsed)
            ? parsed.Value
            : text;
        var status = entry.Status;
        var tags = (status?.Tags ?? []).Concat(entry.InferredTags ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new SS14ServerView(
            address,
            status?.Name ?? address,
            null,
            status?.Players ?? 0,
            status?.SoftMaxPlayers ?? 0,
            tags,
            SS14Tags.Value(tags, SS14Tags.RegionPrefix),
            SS14Tags.Value(tags, SS14Tags.LanguagePrefix),
            SS14Tags.Value(tags, SS14Tags.RolePlayPrefix),
            SS14Tags.Has(tags, SS14Tags.Whitelist),
            SS14Tags.Has(tags, SS14Tags.EighteenPlus),
            Favorite: false,
            InHistory: history?.ContainsKey(address) == true,
            SS14AuthMode.Optional,
            ForkId: null,
            EngineVersion: null,
            GameVersion: null,
            status?.Map,
            status?.RunLevel,
            history is not null && history.TryGetValue(address, out var last) ? last : null,
            "hub:" + hubId);
    }

    /// <summary>Projects a resolved server info into the neutral view.</summary>
    public static SS14ServerView ToView(
        SS14ServerInfo info,
        bool favorite = false,
        DateTimeOffset? lastConnected = null)
    {
        ArgumentNullException.ThrowIfNull(info);
        var tags = info.Tags ?? [];
        return new SS14ServerView(
            info.Address,
            string.IsNullOrWhiteSpace(info.Name) ? info.Address : info.Name,
            info.Description,
            info.Players ?? 0,
            info.SoftMaxPlayers ?? 0,
            tags,
            SS14Tags.Value(tags, SS14Tags.RegionPrefix),
            SS14Tags.Value(tags, SS14Tags.LanguagePrefix),
            SS14Tags.Value(tags, SS14Tags.RolePlayPrefix),
            SS14Tags.Has(tags, SS14Tags.Whitelist),
            SS14Tags.Has(tags, SS14Tags.EighteenPlus),
            favorite,
            InHistory: lastConnected is not null,
            info.Auth?.Mode ?? SS14AuthMode.Optional,
            info.Build?.ForkId,
            info.Build?.EngineVersion,
            info.Build?.Version,
            info.Map,
            info.RunLevel,
            lastConnected,
            info.Source);
    }

    private async Task<SS14ServerInfo?> FetchInfoAsync(
        SS14Address address, CancellationToken ct)
    {
        try
        {
            using var probe = SS14HubClient.ServerProbe(ct);
            using var response = await _http.GetAsync(
                SS14Uris.InfoAddress(address), probe.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content
                .ReadFromJsonAsync<SS14ServerInfo>(SS14Json.Options, probe.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<SS14ServerStatus?> FetchStatusAsync(
        SS14Address address, CancellationToken ct)
    {
        try
        {
            using var probe = SS14HubClient.ServerProbe(ct);
            using var response = await _http.GetAsync(
                SS14Uris.StatusAddress(address), probe.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content
                .ReadFromJsonAsync<SS14ServerStatus>(SS14Json.Options, probe.Token)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException
            or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static SS14ServerInfo MergeStatus(SS14ServerInfo info, SS14ServerStatus status) => info with
    {
        Name = string.IsNullOrWhiteSpace(info.Name) ? status.Name : info.Name,
        Players = status.Players ?? info.Players,
        SoftMaxPlayers = status.SoftMaxPlayers ?? info.SoftMaxPlayers,
        Tags = (status.Tags ?? []).Count > 0 ? status.Tags! : info.Tags,
        Map = status.Map ?? info.Map,
        Preset = status.Preset ?? info.Preset,
        RoundStartTime = status.RoundStartTime ?? info.RoundStartTime,
        RunLevel = status.RunLevel ?? info.RunLevel,
    };

    /// <summary>Fills in the conventional self-hosted archive/manifest URLs when a server says it
    /// auto-zips its content but does not know its own public address.</summary>
    public static SS14ServerInfo InferBuildUrls(SS14ServerInfo info, SS14Address address)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Build is not { } build)
            return info;
        if (!build.Acz && !string.IsNullOrWhiteSpace(build.DownloadUrl))
            return info;

        var inferred = build with
        {
            DownloadUrl = SS14Uris.ClientZipAddress(address).ToString(),
        };
        if (build.Acz)
        {
            inferred = inferred with
            {
                ManifestUrl = SS14Uris.ClientManifestAddress(address).ToString(),
                ManifestDownloadUrl = SS14Uris.ClientManifestDownloadAddress(address).ToString(),
            };
        }
        return info with { Build = inferred };
    }
}
