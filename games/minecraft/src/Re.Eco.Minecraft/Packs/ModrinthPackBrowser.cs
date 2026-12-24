using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;

namespace Re.Eco.Minecraft.Packs;

/// <summary>One modpack discovery hit. It carries only what a picker needs; installability is
/// proved again by resolving a concrete version and inspecting the downloaded archive.</summary>
internal sealed record ModpackSearchHit(
    string Provider,
    string ProjectId,
    string Slug,
    string Title,
    string? Summary,
    string? Author,
    long Downloads,
    string? IconUrl);

/// <summary>One installable modpack version and the exact <c>.mrpack</c> file it publishes.</summary>
internal sealed record ModpackVersion(
    string Provider,
    string ProjectId,
    string VersionId,
    string Name,
    string VersionNumber,
    IReadOnlyList<string> GameVersions,
    IReadOnlyList<string> Loaders,
    Uri DownloadUrl,
    string FileName,
    IReadOnlyDictionary<string, string> Hashes,
    long ExactSize,
    DateTimeOffset PublishedUtc);

/// <summary>Modrinth modpack discovery and download: the pack browser a launcher needs so a person
/// can install a pack by name instead of finding a file first. It reads only the Modrinth API and
/// its CDN, verifies the archive against the published digest and exact size, and hands the local
/// file to the same pack import path a manually downloaded archive uses.</summary>
internal sealed class ModrinthPackBrowser
{
    private const string ProviderName = "modrinth";
    private const string ApiBase = "https://api.modrinth.com/v2/";
    private const string CdnPrefix = "https://cdn.modrinth.com/";
    private const long MaxArchiveBytes = 8L * 1024 * 1024 * 1024;
    private const int MaxSearchLimit = 50;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;

    public ModrinthPackBrowser(HttpClient http) =>
        _http = http ?? throw new ArgumentNullException(nameof(http));

    /// <summary>Searches Modrinth's modpack catalogue. A null game version or loader does not filter;
    /// a non-null one becomes the same facet the website uses, so a pack with no matching version is
    /// not offered as installable.</summary>
    public async Task<IReadOnlyList<ModpackSearchHit>> SearchAsync(
        string query,
        int limit = 20,
        string? minecraftVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        limit = Math.Clamp(limit, 1, MaxSearchLimit);
        var url = ModrinthSearchResponse.Url("modpack", query, limit, 0, minecraftVersion, loader);
        using var response = await GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<ModrinthSearchResponse>(Json, ct)
            .ConfigureAwait(false)
            ?? throw new PackResolutionException("Modrinth returned an empty search response.");
        return (body.Hits ?? [])
            .Where(hit => !string.IsNullOrWhiteSpace(hit.ProjectId))
            .Select(hit => new ModpackSearchHit(
                ProviderName,
                hit.ProjectId!,
                hit.Slug ?? hit.ProjectId!,
                hit.Title ?? hit.Slug ?? hit.ProjectId!,
                Clean(hit.Description),
                Clean(hit.Author),
                hit.Downloads,
                Clean(hit.IconUrl)))
            .ToArray();
    }

    /// <summary>Resolves the newest compatible modpack version, or one exact version, and selects
    /// its <c>.mrpack</c> file. A version with no mrpack file is not installable and is skipped; a
    /// version filter that matches nothing is a refusal, not a silent fallback.</summary>
    public async Task<ModpackVersion> ResolveAsync(
        string projectId,
        string? version = null,
        string? minecraftVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var url = $"{ApiBase}project/{Uri.EscapeDataString(projectId.Trim())}/version";
        using var response = await GetAsync(url, ct).ConfigureAwait(false);
        var versions = await response.Content.ReadFromJsonAsync<IReadOnlyList<ModrinthVersion>>(Json, ct)
            .ConfigureAwait(false)
            ?? [];

        var candidates = versions
            .Select(Map)
            .Where(version => version is not null)
            .Cast<ModpackVersion>()
            .Where(candidate => string.IsNullOrWhiteSpace(minecraftVersion)
                || candidate.GameVersions.Contains(minecraftVersion, StringComparer.Ordinal))
            .Where(candidate => string.IsNullOrWhiteSpace(loader)
                || candidate.Loaders.Contains(loader, StringComparer.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(version))
        {
            candidates = candidates.Where(candidate =>
                string.Equals(candidate.VersionId, version, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.VersionNumber, version, StringComparison.OrdinalIgnoreCase));
        }

        return candidates
            .OrderByDescending(candidate => candidate.PublishedUtc)
            .ThenByDescending(candidate => candidate.VersionNumber, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.VersionId, StringComparer.Ordinal)
            .FirstOrDefault()
            ?? throw new PackResolutionException(
                $"Modrinth project '{projectId}' has no installable .mrpack version"
                + (string.IsNullOrWhiteSpace(version) ? string.Empty : $" '{version}'")
                + (string.IsNullOrWhiteSpace(minecraftVersion)
                    ? string.Empty
                    : $" for Minecraft '{minecraftVersion}'")
                + (string.IsNullOrWhiteSpace(loader) ? string.Empty : $" and '{loader}'")
                + ".");
    }

    /// <summary>Downloads one resolved archive into a content-addressed cache path, verifying the
    /// published size and digest before it becomes visible. A cache hit is verified again, so a
    /// truncated file left by a crash is not treated as a pack.</summary>
    public async Task<string> DownloadAsync(
        ModpackVersion version,
        string cacheDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        if (!version.DownloadUrl.AbsoluteUri.StartsWith(CdnPrefix, StringComparison.Ordinal))
            throw new PackResolutionException(
                $"Modrinth returned an archive outside its CDN: {version.DownloadUrl}.");
        if (version.ExactSize <= 0 || version.ExactSize > MaxArchiveBytes)
            throw new PackResolutionException(
                $"The pack archive declares {version.ExactSize} bytes, outside the accepted range.");

        PathSafety.FileStem(version.FileName, 255);
        var name = version.FileName.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
            ? version.FileName
            : version.FileName + ".mrpack";
        var key = version.Hashes.TryGetValue("sha512", out var sha512)
            ? sha512
            : version.VersionId;
        var directory = Path.Combine(cacheDirectory, key);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, name);
        if (File.Exists(target))
        {
            var existing = new FileInfo(target);
            if (existing.Length == version.ExactSize
                && await VerifyAsync(target, version.Hashes, version.ExactSize, ct).ConfigureAwait(false))
                return target;
            File.Delete(target);
        }

        var temp = target + ".part-" + Guid.NewGuid().ToString("N");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, version.DownloadUrl);
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new PackResolutionException(
                    $"Modrinth refused the pack download ({(int)response.StatusCode} {response.ReasonPhrase}).");
            if (response.Content.Headers.ContentLength is { } length
                && length > 0 && length != version.ExactSize)
            {
                throw new PackResolutionException(
                    $"The pack download advertises {length} bytes but the version published {version.ExactSize}.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var sha512Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
            using var sha1Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            // The download handle must be closed before the atomic rename. Linux permits renaming
            // an open file; Windows refuses it while the destination handle is still open.
            await using (var destination = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > version.ExactSize)
                        throw new PackResolutionException(
                            "The pack download exceeded the exact size its version published.");
                    sha512Hash.AppendData(buffer, 0, read);
                    sha1Hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            if (total != version.ExactSize)
                throw new PackResolutionException(
                    $"The pack download ended at {total} bytes, not the published {version.ExactSize}.");

            VerifyDigest("sha512", sha512Hash.GetHashAndReset(), version.Hashes);
            VerifyDigest("sha1", sha1Hash.GetHashAndReset(), version.Hashes);
            File.Move(temp, target);
            return target;
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    private async Task<HttpResponseMessage> GetAsync(string url, CancellationToken ct)
    {
        if (!url.StartsWith(ApiBase, StringComparison.Ordinal))
            throw new PackResolutionException("The pack browser refused a non-Modrinth API address.");
        var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new PackResolutionException(
                status == 404
                    ? "Modrinth has no such project."
                    : $"Modrinth answered {status} for the pack catalogue.");
        }
        return response;
    }

    private static ModpackVersion? Map(ModrinthVersion version)
    {
        var file = version.Files.FirstOrDefault(candidate =>
                candidate.Filename?.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) == true
                && candidate.Primary)
            ?? version.Files.FirstOrDefault(candidate =>
                candidate.Filename?.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) == true);
        if (file is null
            || string.IsNullOrWhiteSpace(version.Id)
            || string.IsNullOrWhiteSpace(file.Url)
            || !Uri.TryCreate(file.Url, UriKind.Absolute, out var url)
            || !url.AbsoluteUri.StartsWith(CdnPrefix, StringComparison.Ordinal))
            return null;

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(file.Hashes?.Sha512))
            hashes["sha512"] = file.Hashes!.Sha512!.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(file.Hashes?.Sha1))
            hashes["sha1"] = file.Hashes!.Sha1!.ToLowerInvariant();
        if (hashes.Count == 0)
            return null;

        return new ModpackVersion(
            ProviderName,
            version.ProjectId ?? string.Empty,
            version.Id!,
            version.Name ?? version.VersionNumber ?? version.Id!,
            version.VersionNumber ?? version.Id!,
            version.GameVersions ?? [],
            version.Loaders ?? [],
            url,
            file.Filename ?? "pack.mrpack",
            hashes,
            file.Size,
            version.DatePublished);
    }

    private static async Task<bool> VerifyAsync(
        string path,
        IReadOnlyDictionary<string, string> hashes,
        long expectedSize,
        CancellationToken ct)
    {
        if (new FileInfo(path).Length != expectedSize)
            return false;
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var sha512 = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            sha512.AppendData(buffer, 0, read);
            sha1.AppendData(buffer, 0, read);
        }
        return DigestMatches("sha512", sha512.GetHashAndReset(), hashes)
            && DigestMatches("sha1", sha1.GetHashAndReset(), hashes);
    }

    private static void VerifyDigest(
        string algorithm,
        byte[] actual,
        IReadOnlyDictionary<string, string> expected)
    {
        if (!DigestMatches(algorithm, actual, expected))
            throw new PackResolutionException(
                $"The pack archive failed its {algorithm} digest; refusing to install unverified bytes.");
    }

    private static bool DigestMatches(
        string algorithm,
        byte[] actual,
        IReadOnlyDictionary<string, string> expected) =>
        !expected.TryGetValue(algorithm, out var value)
        || string.Equals(Convert.ToHexStringLower(actual), value, StringComparison.OrdinalIgnoreCase);

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

}

internal sealed record ModrinthSearchResponse
{
    [JsonPropertyName("hits")]
    public IReadOnlyList<ModrinthHit>? Hits { get; init; }

    internal static string Url(string type, string query, int limit, int offset, string? version, string? loader)
    {
        var facets = new List<string[]> { new[] { $"project_type:{type}" } };
        if (!string.IsNullOrWhiteSpace(version)) facets.Add([$"versions:{version}"]);
        if (!string.IsNullOrWhiteSpace(loader)) facets.Add([$"categories:{loader}"]);
        return $"https://api.modrinth.com/v2/search?query={Uri.EscapeDataString(query.Trim())}"
            + $"&limit={limit}&index={(string.IsNullOrWhiteSpace(query) ? "downloads" : "relevance")}"
            + (offset > 0 ? $"&offset={offset}" : "")
            + $"&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
    }
}

internal sealed record ModrinthHit
{
    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("title")]
    public string? Title { get; init; }

    [JsonPropertyName("description")]
    public string? Description { get; init; }

    [JsonPropertyName("author")]
    public string? Author { get; init; }

    [JsonPropertyName("downloads")]
    public long Downloads { get; init; }

    [JsonPropertyName("icon_url")]
    public string? IconUrl { get; init; }
}

internal sealed record ModrinthVersion
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("version_number")]
    public string? VersionNumber { get; init; }

    [JsonPropertyName("game_versions")]
    public IReadOnlyList<string>? GameVersions { get; init; }

    [JsonPropertyName("loaders")]
    public IReadOnlyList<string>? Loaders { get; init; }

    [JsonPropertyName("date_published")]
    public DateTimeOffset DatePublished { get; init; }

    [JsonPropertyName("files")]
    public IReadOnlyList<ModrinthFile> Files { get; init; } = [];
}

internal sealed record ModrinthFile
{
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("filename")]
    public string? Filename { get; init; }

    [JsonPropertyName("primary")]
    public bool Primary { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("hashes")]
    public ModrinthHashes? Hashes { get; init; }
}

internal sealed record ModrinthHashes
{
    [JsonPropertyName("sha1")]
    public string? Sha1 { get; init; }

    [JsonPropertyName("sha512")]
    public string? Sha512 { get; init; }
}
