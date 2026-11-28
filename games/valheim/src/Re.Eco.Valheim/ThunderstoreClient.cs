using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Valheim;

/// <summary>The Thunderstore surface a Valheim install needs: search, latest and exact package
/// metadata, and package bytes. Isolated behind an interface so dependency resolution and profile
/// writes are tested without the network.</summary>
public interface IThunderstoreClient
{
    /// <summary>Searches the Valheim community, newest first.</summary>
    Task<ThunderstoreSearchPage> SearchAsync(
        string query,
        int limit,
        CancellationToken ct);

    /// <summary>Reads the latest version of one package.</summary>
    Task<ThunderstorePackageVersion> GetLatestAsync(
        string @namespace,
        string name,
        CancellationToken ct);

    /// <summary>Reads one exact package version.</summary>
    Task<ThunderstorePackageVersion> GetVersionAsync(
        string @namespace,
        string name,
        string version,
        CancellationToken ct);

    /// <summary>Downloads the package zip bytes for one exact version.</summary>
    Task<byte[]> DownloadAsync(ThunderstorePackageVersion version, CancellationToken ct);
}

/// <summary>The public Thunderstore HTTP client for the Valheim community. Every request carries a
/// User-Agent; 404, 429 and transport failures become typed exceptions. The client never
/// authenticates, never publishes and never touches a local game directory.</summary>
public sealed class ThunderstoreClient(HttpClient http, string community = "valheim")
    : IThunderstoreClient
{
    /// <summary>The User-Agent every request identifies itself with.</summary>
    public const string UserAgent = "Rook-Valheim/1.0";

    private static readonly Uri BaseAddress = new("https://thunderstore.io/");

    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>Reads the newest matching packages; <paramref name="limit"/> is clamped to 1-100.</summary>
    public async Task<ThunderstoreSearchPage> SearchAsync(
        string query,
        int limit,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        var take = Math.Clamp(limit, 1, 100);
        var packages = new List<ThunderstorePackageSummary>();
        var total = 0;
        // Fetch enough rows to rank name matches first: Thunderstore's q= also matches descriptions
        // and dependency text, so the package a person typed can sit below unrelated recent mods.
        var fetch = Math.Min(100, Math.Max(25, take * 5));
        for (var page = 1; packages.Count < fetch && page <= 20; page++)
        {
            var uri = new Uri(
                BaseAddress,
                $"api/cyberstorm/listing/{Uri.EscapeDataString(community)}/"
                + $"?ordering=last-updated&page={page}&q={Uri.EscapeDataString(query)}");
            var document = await GetJsonAsync<SearchDto>(uri, ct).ConfigureAwait(false);
            total = document.Count;
            if (document.Results.Count == 0)
                break;
            packages.AddRange(document.Results.Select(Map));
            if (document.Results.Count < 25)
                break;
        }
        return new ThunderstoreSearchPage(
            Rank(packages, query).Take(take).ToArray(),
            total);
    }

    /// <summary>Exact, prefix and substring name matches rank above description-only hits; the
    /// API's own order breaks ties.</summary>
    private static IEnumerable<ThunderstorePackageSummary> Rank(
        IReadOnlyList<ThunderstorePackageSummary> packages,
        string query)
    {
        var text = query.Trim();
        if (text.Length == 0)
            return packages;
        return packages
            .Select((package, index) => (package, index, rank: RankOf(package, text)))
            .OrderBy(item => item.rank)
            .ThenBy(item => item.index)
            .Select(item => item.package);
    }

    private static int RankOf(ThunderstorePackageSummary package, string query)
    {
        if (package.Name.Equals(query, StringComparison.OrdinalIgnoreCase)
            || package.FullName.Equals(query, StringComparison.OrdinalIgnoreCase)
            || package.Key.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
        if (package.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 1;
        if (package.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 2;
        if (package.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 3;
        if (package.Namespace.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 4;
        return 5;
    }

    /// <summary>Reads the latest package version.</summary>
    public async Task<ThunderstorePackageVersion> GetLatestAsync(
        string @namespace,
        string name,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var uri = PackageUri(@namespace, name);
        var document = await GetJsonAsync<PackageDto>(uri, ct).ConfigureAwait(false);
        if (document.Latest is null)
        {
            throw new ThunderstoreNotFoundException(
                $"Thunderstore package {@namespace}/{name} has no published version.");
        }
        return Map(@namespace, name, document.Latest);
    }

    /// <summary>Reads one exact package version.</summary>
    public async Task<ThunderstorePackageVersion> GetVersionAsync(
        string @namespace,
        string name,
        string version,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var uri = new Uri(
            BaseAddress,
            $"api/experimental/package/{Uri.EscapeDataString(@namespace)}/"
            + $"{Uri.EscapeDataString(name)}/{Uri.EscapeDataString(version)}/");
        var document = await GetJsonAsync<VersionDto>(uri, ct).ConfigureAwait(false);
        return Map(@namespace, name, document);
    }

    /// <summary>Downloads one package zip.</summary>
    public async Task<byte[]> DownloadAsync(
        ThunderstorePackageVersion version,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        ct.ThrowIfCancellationRequested();
        var response = await SendAsync(
            new HttpRequestMessage(HttpMethod.Get, version.DownloadUrl), ct).ConfigureAwait(false);
        using (response)
        {
            await EnsureSuccessAsync(response, $"download {version.FullName}", ct)
                .ConfigureAwait(false);
            return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        }
    }

    private static Uri PackageUri(string @namespace, string name) =>
        new(
            BaseAddress,
            $"api/experimental/package/{Uri.EscapeDataString(@namespace)}/"
            + $"{Uri.EscapeDataString(name)}/");

    private async Task<T> GetJsonAsync<T>(Uri uri, CancellationToken ct)
    {
        var response = await SendAsync(
            new HttpRequestMessage(HttpMethod.Get, uri), ct).ConfigureAwait(false);
        using (response)
        {
            await EnsureSuccessAsync(response, uri.AbsolutePath, ct).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            try
            {
                return JsonSerializer.Deserialize<T>(bytes, JsonOptions)
                    ?? throw new ThunderstoreNetworkException(
                        $"Thunderstore returned an empty document for {uri.AbsolutePath}.");
            }
            catch (JsonException exception)
            {
                throw new ThunderstoreNetworkException(
                    $"Thunderstore returned an unreadable document for {uri.AbsolutePath}: "
                    + exception.Message,
                    exception);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct)
    {
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
        }
        catch (HttpRequestException exception)
        {
            throw new ThunderstoreNetworkException(
                $"Could not reach Thunderstore: {exception.Message}", exception);
        }
        catch (TaskCanceledException exception) when (!ct.IsCancellationRequested)
        {
            throw new ThunderstoreNetworkException(
                "Thunderstore did not answer in time.", exception);
        }
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string request,
        CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new ThunderstoreNotFoundException(
                $"Thunderstore has no {request}.");
        }
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new ThunderstoreRateLimitedException(
                "Thunderstore rate-limited the request; wait a moment and retry.");
        }
        var detail = string.Empty;
        try
        {
            detail = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException)
        {
            // The status code is the useful part when the body is unreadable.
        }
        throw new ThunderstoreNetworkException(
            $"Thunderstore answered {(int)response.StatusCode} for {request}"
            + (string.IsNullOrWhiteSpace(detail) ? "." : $": {Trim(detail)}"));
    }

    private static string Trim(string text)
    {
        var single = string.Join(' ', text.Split(
            ['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return single.Length <= 200 ? single : single[..200] + "...";
    }

    private static ThunderstorePackageSummary Map(ListingDto listing) =>
        new(
            listing.Namespace ?? string.Empty,
            listing.Name ?? string.Empty,
            listing.Description,
            listing.DownloadCount,
            ParseDate(listing.LastUpdated),
            listing.Deprecated,
            listing.IconUrl);

    private static ThunderstorePackageVersion Map(
        string @namespace,
        string name,
        VersionDto version) =>
        new(
            string.IsNullOrWhiteSpace(version.Namespace) ? @namespace : version.Namespace,
            string.IsNullOrWhiteSpace(version.Name) ? name : version.Name,
            version.VersionNumber ?? string.Empty,
            version.Description,
            version.DownloadUrl ?? string.Empty,
            version.Dependencies ?? [],
            version.Icon);

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, out var parsed) ? parsed : null;

    private sealed class SearchDto
    {
        public int Count { get; set; }

        public List<ListingDto> Results { get; set; } = [];
    }

    private sealed class ListingDto
    {
        [JsonPropertyName("namespace")]
        public string? Namespace { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("download_count")]
        public long DownloadCount { get; set; }

        [JsonPropertyName("last_updated")]
        public string? LastUpdated { get; set; }

        [JsonPropertyName("is_deprecated")]
        public bool Deprecated { get; set; }

        [JsonPropertyName("icon_url")]
        public string? IconUrl { get; set; }
    }

    private sealed class PackageDto
    {
        public VersionDto? Latest { get; set; }
    }

    private sealed class VersionDto
    {
        [JsonPropertyName("namespace")]
        public string? Namespace { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("version_number")]
        public string? VersionNumber { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [JsonPropertyName("download_url")]
        public string? DownloadUrl { get; set; }

        [JsonPropertyName("icon")]
        public string? Icon { get; set; }

        [JsonPropertyName("dependencies")]
        public List<string>? Dependencies { get; set; }
    }
}
