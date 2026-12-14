using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>Where the official hub and build services live and how long a hub snapshot stays
/// fresh. Every URL is configuration; a fork can point the module at its own services without a
/// code change.</summary>
public sealed record SS14HubOptions
{
    /// <summary>The primary official hub base URL.</summary>
    public string OfficialHubUrl { get; init; } = "https://hub.spacestation14.com/";
    /// <summary>The official hub fallback base URL.</summary>
    public string OfficialHubFallbackUrl { get; init; } = "https://hub.fallback.spacestation14.com/";
    /// <summary>Extra hub URLs from deployment settings, comma- or semicolon-separated.</summary>
    public string? ExtraHubUrls { get; init; }
    /// <summary>Suppresses the built-in official hub.</summary>
    public bool DisableOfficialHub { get; init; }
    /// <summary>Cache root for hub snapshots.</summary>
    public required string CacheDirectory { get; init; }
    /// <summary>How long a snapshot is served without re-fetching.</summary>
    public TimeSpan FreshFor { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>One hub fetch: the entries, when they were read, and whether they are a stale cache
/// after a network failure.</summary>
public sealed record SS14HubSnapshot(
    SS14Hub Hub,
    IReadOnlyList<SS14HubEntry> Servers,
    DateTimeOffset FetchedAt,
    bool Stale,
    string? Warning);

/// <summary>Reads hub server lists and per-server info through the upstream HTTP protocol, with
/// a bounded on-disk snapshot so an offline start still shows the last known servers.</summary>
public sealed class SS14HubClient
{
    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    /// <summary>The per-server budget for <c>/info</c> and <c>/status</c> probes. A shared
    /// <see cref="HttpClient"/> keeps its own long timeout for large transfers; one unresponsive
    /// server must not make a hub list wait for it.</summary>
    internal static readonly TimeSpan ServerProbeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Starts a linked probe token bounded by <see cref="ServerProbeTimeout"/>.</summary>
    internal static CancellationTokenSource ServerProbe(CancellationToken ct)
    {
        var probe = CancellationTokenSource.CreateLinkedTokenSource(ct);
        probe.CancelAfter(ServerProbeTimeout);
        return probe;
    }

    private readonly HttpClient _http;
    private readonly SS14HubOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the client over the shared HTTP client and cache root.</summary>
    public SS14HubClient(HttpClient http, SS14HubOptions options, TimeProvider? time = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The configured hubs: the official one first, then user hubs in stable order.</summary>
    public IReadOnlyList<SS14Hub> Hubs(IReadOnlyList<SS14Hub> userHubs)
    {
        ArgumentNullException.ThrowIfNull(userHubs);
        var hubs = new List<SS14Hub>();
        if (!_options.DisableOfficialHub)
        {
            hubs.Add(new SS14Hub
            {
                Id = "official",
                Name = "Official SS14 hub",
                Url = WithSlash(_options.OfficialHubUrl),
                FallbackUrl = WithSlash(_options.OfficialHubFallbackUrl),
                Official = true,
            });
        }
        foreach (var raw in Split(_options.ExtraHubUrls))
        {
            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                continue;
            if (!hubs.Any(hub => string.Equals(hub.Url, WithSlash(raw), StringComparison.OrdinalIgnoreCase)))
            {
                hubs.Add(new SS14Hub
                {
                    Id = "configured-" + hubs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Name = "Configured hub " + uri.Host,
                    Url = WithSlash(raw),
                });
            }
        }
        foreach (var hub in userHubs)
        {
            if (hub.Enabled)
                hubs.Add(hub);
        }
        return hubs;
    }

    /// <summary>Fetches one hub, falling back to its mirror and then to its last snapshot.</summary>
    public async Task<SS14HubSnapshot> FetchAsync(
        SS14Hub hub,
        bool refresh = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hub);
        var cachePath = CachePath(hub);
        var cached = await ReadCacheAsync(cachePath, ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        if (!refresh && cached is not null && now - cached.FetchedAt < _options.FreshFor)
            return cached;

        var errors = new List<string>();
        foreach (var baseUrl in new[] { hub.Url, hub.FallbackUrl })
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
                continue;
            try
            {
                var uri = new Uri(new Uri(WithSlash(baseUrl)), "api/servers");
                using var response = await _http.GetAsync(uri, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    errors.Add($"{uri}: {(int)response.StatusCode}");
                    continue;
                }
                var entries = await response.Content
                    .ReadFromJsonAsync<SS14HubEntry[]>(SS14Json.Options, ct)
                    .ConfigureAwait(false) ?? [];
                var snapshot = new SS14HubSnapshot(
                    hub,
                    [.. entries.Where(entry => !string.IsNullOrWhiteSpace(entry.Address))],
                    _time.GetUtcNow(),
                    Stale: false,
                    Warning: null);
                await WriteCacheAsync(cachePath, snapshot, ct).ConfigureAwait(false);
                return snapshot;
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException
                or TaskCanceledException && !ct.IsCancellationRequested)
            {
                errors.Add($"{baseUrl}: {exception.Message}");
            }
        }

        if (cached is not null)
        {
            return cached with
            {
                Stale = true,
                Warning = "The hub could not be reached; showing the last cached server list. "
                    + string.Join("; ", errors),
            };
        }

        throw new SS14Exception(
            "ss14.hub-unreachable",
            $"Hub '{hub.Name}' could not be reached: {string.Join("; ", errors)}.");
    }

    /// <summary>Reads the last cached snapshot for one hub without touching the network. Returns
    /// null when no cache exists or it cannot be read.</summary>
    public Task<SS14HubSnapshot?> ReadCachedAsync(
        SS14Hub hub, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hub);
        return ReadCacheAsync(CachePath(hub), ct);
    }

    /// <summary>Reads one server's info through a hub's info proxy.</summary>
    public async Task<SS14ServerInfo?> InfoAsync(
        SS14Hub hub,
        string address,
        CancellationToken ct = default)
    {
        var errors = new List<string>();
        // One budget for the whole server, not one per mirror: a dead primary must not double it.
        using var probe = ServerProbe(ct);
        foreach (var baseUrl in new[] { hub.Url, hub.FallbackUrl })
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
                continue;
            try
            {
                var baseUri = new Uri(WithSlash(baseUrl));
                var uri = new Uri(
                    baseUri,
                    "api/servers/info?url=" + Uri.EscapeDataString(address));
                using var response = await _http.GetAsync(uri, probe.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    errors.Add($"{uri}: {(int)response.StatusCode}");
                    continue;
                }
                var info = await response.Content
                    .ReadFromJsonAsync<SS14ServerInfo>(SS14Json.Options, probe.Token)
                    .ConfigureAwait(false);
                return info is null ? null : info with { Address = address, Source = "hub" };
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException
                or TaskCanceledException && !ct.IsCancellationRequested)
            {
                errors.Add($"{baseUrl}: {exception.Message}");
            }
        }
        _ = errors;
        return null;
    }

    private string CachePath(SS14Hub hub) => Path.Combine(
        _options.CacheDirectory,
        "hubs",
        Safe(hub.Id) + ".json");

    private static async Task<SS14HubSnapshot?> ReadCacheAsync(
        string path, CancellationToken ct)
    {
        try
        {
            return await AtomicFile.ReadJsonAsync<SS14HubSnapshot>(path, CacheJson, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    private static async Task WriteCacheAsync(
        string path, SS14HubSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            await AtomicFile.WriteJsonAsync(path, snapshot, CacheJson, ct: ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A read-only cache must not make the network path fail; the list is still usable.
        }
    }

    private static IEnumerable<string> Split(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries
                | StringSplitOptions.TrimEntries);

    private static string WithSlash(string value)
    {
        var trimmed = value.Trim();
        return trimmed.EndsWith('/') ? trimmed : trimmed + "/";
    }

    private static string Safe(string value) => new(
        value.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'
            ? character
            : '-').ToArray());
}
