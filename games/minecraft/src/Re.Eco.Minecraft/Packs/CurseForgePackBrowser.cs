using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.GameKit;

namespace Re.Eco.Minecraft.Packs;

/// <summary>CurseForge modpack discovery and download, the counterpart of
/// <see cref="ModrinthPackBrowser"/> for the keyed CurseForge API. It reads the modpack class of the
/// CurseForge catalogue, resolves the newest file for the requested Minecraft release and loader,
/// and downloads it from CurseForge's CDN after checking the published size and hash. The archive it
/// lands is the same CurseForge format a person could download by hand, so the existing
/// <c>pack import</c> path inspects it and resolves its files through the keyed resolver.</summary>
internal sealed class CurseForgePackBrowser
{
    private const string ProviderName = "curseforge";
    private const string ApiBase = "https://api.curseforge.com/v1/";
    private const string CdnSuffix = "forgecdn.net";
    private const int MinecraftGameId = 432;
    private const int ModpackClassId = 4471;
    private const int SortByPopularity = 2;
    private const int ReleaseTypeRelease = 1;
    private const int MaxSearchLimit = 50;
    private const int FilePageSize = 50;
    private const int MaxFilePages = 5;
    private const long MaxArchiveBytes = 8L * 1024 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string? _apiKey;
    private readonly HttpClient _http;

    public CurseForgePackBrowser(string? apiKey, HttpClient http)
    {
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    /// <summary>Searches the CurseForge modpack class. A game version or loader becomes the API's
    /// own filter; returned hits are additionally checked against their file index, so a pack that
    /// only publishes files for another release is not offered as installable.</summary>
    public async Task<IReadOnlyList<ModpackSearchHit>> SearchAsync(
        string query,
        int limit = 20,
        string? minecraftVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        limit = Math.Clamp(limit, 1, MaxSearchLimit);
        var url = $"{ApiBase}mods/search?gameId={MinecraftGameId}&classId={ModpackClassId}"
            + (string.IsNullOrWhiteSpace(query) ? "" : $"&searchFilter={Uri.EscapeDataString(query.Trim())}")
            + $"&pageSize={limit}&sortField={SortByPopularity}&sortOrder=desc";
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
            url += $"&gameVersion={Uri.EscapeDataString(minecraftVersion.Trim())}";
        var loaderType = LoaderType(loader);
        if (loaderType != 0)
            url += $"&modLoaderType={loaderType}";

        using var response = await GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<CurseForgeSearchResponse>(Json, ct)
            .ConfigureAwait(false)
            ?? throw new PackResolutionException("CurseForge returned an empty search response.");
        return (body.Data ?? [])
            .Where(mod => mod.Id > 0)
            .Where(mod => Matches(mod, minecraftVersion, loaderType))
            .Select(mod => new ModpackSearchHit(
                ProviderName,
                mod.Id.ToString(),
                Clean(mod.Slug) ?? mod.Id.ToString(),
                Clean(mod.Name) ?? Clean(mod.Slug) ?? mod.Id.ToString(),
                Clean(mod.Summary),
                Clean(mod.Authors?.FirstOrDefault()?.Name),
                mod.DownloadCount,
                Clean(mod.Logo?.ThumbnailUrl) ?? Clean(mod.Logo?.Url)))
            .ToArray();
    }

    /// <summary>Resolves the newest compatible modpack file, or one exact file id. A file the author
    /// withheld (<c>downloadUrl</c> null) or that points outside CurseForge's HTTPS CDN is not
    /// installable; a filter that matches nothing is a refusal, not a silent fallback.</summary>
    public async Task<ModpackVersion> ResolveAsync(
        int projectId,
        int? versionId = null,
        string? minecraftVersion = null,
        string? loader = null,
        CancellationToken ct = default)
    {
        if (projectId <= 0)
            throw new PackResolutionException(
                "A CurseForge modpack is identified by a numeric project id.");

        IReadOnlyList<CurseForgeFileData> files = versionId is { } exact
            ? [await GetFileAsync(projectId, exact, ct).ConfigureAwait(false)]
            : await GetFilesAsync(projectId, minecraftVersion, loader, ct).ConfigureAwait(false);
        var loaderType = LoaderType(loader);

        var installable = files
            .Where(file => file.Id > 0 && !string.IsNullOrWhiteSpace(file.FileName))
            .Where(file => TryCdnHttps(file.DownloadUrl, out _))
            .Where(file => Matches(file, minecraftVersion, loader))
            .ToArray();
        if (installable.Length == 0)
            throw new PackResolutionException(
                $"CurseForge project '{projectId}' has no installable modpack file"
                + (versionId is { } requested ? $" '{requested}'" : string.Empty)
                + (string.IsNullOrWhiteSpace(minecraftVersion)
                    ? string.Empty
                    : $" for Minecraft '{minecraftVersion}'")
                + (loaderType == 0 ? string.Empty : $" and '{loader}'")
                + ". Its files may be withheld by the author or published outside CurseForge.");

        // Prefer a release over a beta or alpha, then the newest file; the file id breaks a tie so
        // the decision does not depend on the catalogue order.
        var selected = installable
            .OrderBy(file => file.ReleaseType == ReleaseTypeRelease ? 0 : 1)
            .ThenByDescending(file => file.FileDate)
            .ThenByDescending(file => file.Id)
            .First();
        TryCdnHttps(selected.DownloadUrl, out var downloadUrl);

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var hash in selected.Hashes ?? [])
        {
            var algorithm = hash.Algo switch
            {
                1 => "sha1",
                2 => "md5",
                _ => null,
            };
            if (algorithm is not null && !string.IsNullOrWhiteSpace(hash.Value))
                hashes[algorithm] = hash.Value.Trim().ToLowerInvariant();
        }

        return new ModpackVersion(
            ProviderName,
            projectId.ToString(),
            selected.Id.ToString(),
            Clean(selected.DisplayName) ?? selected.FileName!,
            Clean(selected.DisplayName) ?? selected.Id.ToString(),
            selected.GameVersions ?? [],
            LoaderNames(selected, loaderType),
            downloadUrl,
            selected.FileName!,
            hashes,
            selected.FileLength,
            selected.FileDate);
    }

    /// <summary>Downloads one resolved archive into a cache path keyed by the file's own identity,
    /// verifying the exact size and every published hash before an atomic rename makes it visible. A
    /// cache hit is verified again, so a truncated file left by a crash is never treated as a pack.</summary>
    public async Task<string> DownloadAsync(
        ModpackVersion version,
        string cacheDirectory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheDirectory);
        if (!TryCdnHttps(version.DownloadUrl.AbsoluteUri, out var downloadUrl))
            throw new PackResolutionException(
                $"CurseForge returned an archive outside its HTTPS CDN: {version.DownloadUrl}.");
        if (version.ExactSize <= 0 || version.ExactSize > MaxArchiveBytes)
            throw new PackResolutionException(
                $"The pack archive declares {version.ExactSize} bytes, outside the accepted range.");

        PathSafety.FileStem(version.FileName, 255);
        var name = version.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            ? version.FileName
            : version.FileName + ".zip";
        var key = version.Hashes.TryGetValue("sha1", out var sha1)
            ? "sha1-" + sha1
            : "file-" + version.VersionId;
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
            using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
            using var response = await _http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new PackResolutionException(
                    "CurseForge refused the pack download "
                    + $"({(int)response.StatusCode} {response.ReasonPhrase}).");
            if (response.Content.Headers.ContentLength is { } length
                && length > 0 && length != version.ExactSize)
            {
                throw new PackResolutionException(
                    $"The pack download advertises {length} bytes but the file published {version.ExactSize}.");
            }

            await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var sha1Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            using var md5Hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            // The download handle must be closed before the atomic rename. Linux permits renaming an
            // open file; Windows refuses it while the destination handle is still open.
            await using (var destination = new FileStream(
                temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > version.ExactSize)
                        throw new PackResolutionException(
                            "The pack download exceeded the exact size its file published.");
                    sha1Hash.AppendData(buffer, 0, read);
                    md5Hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }
            if (total != version.ExactSize)
                throw new PackResolutionException(
                    $"The pack download ended at {total} bytes, not the published {version.ExactSize}.");

            VerifyDigest("sha1", sha1Hash.GetHashAndReset(), version.Hashes);
            VerifyDigest("md5", md5Hash.GetHashAndReset(), version.Hashes);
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
            throw new PackResolutionException("The pack browser refused a non-CurseForge API address.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // A configured key rides only on API requests, never on a CDN archive download and never in
        // output. In the guest sandbox the host credential grant injects the header instead.
        if (_apiKey is not null)
            request.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            response.Dispose();
            throw new PackResolutionException(status switch
            {
                404 => "CurseForge has no such modpack.",
                401 or 403 => "CurseForge refused the API key; check RELIB_CURSEFORGE_API_KEY.",
                _ => $"CurseForge answered {status} for the modpack catalogue.",
            });
        }
        return response;
    }

    private async Task<IReadOnlyList<CurseForgeFileData>> GetFilesAsync(
        int projectId,
        string? minecraftVersion,
        string? loader,
        CancellationToken ct)
    {
        var loaderType = LoaderType(loader);
        var files = new List<CurseForgeFileData>();
        for (var page = 0; page < MaxFilePages; page++)
        {
            var url = $"{ApiBase}mods/{projectId}/files"
                + $"?pageSize={FilePageSize}&index={page * FilePageSize}";
            if (!string.IsNullOrWhiteSpace(minecraftVersion))
                url += $"&gameVersion={Uri.EscapeDataString(minecraftVersion.Trim())}";
            if (loaderType != 0)
                url += $"&modLoaderType={loaderType}";
            using var response = await GetAsync(url, ct).ConfigureAwait(false);
            var body = await response.Content.ReadFromJsonAsync<CurseForgeFilesResponse>(Json, ct)
                .ConfigureAwait(false);
            var data = body?.Data ?? [];
            files.AddRange(data);
            if (data.Count < FilePageSize)
                break;
        }
        return files;
    }

    private async Task<CurseForgeFileData> GetFileAsync(
        int projectId,
        int fileId,
        CancellationToken ct)
    {
        var url = $"{ApiBase}mods/{projectId}/files/{fileId}";
        using var response = await GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync<CurseForgeFileEnvelope>(Json, ct)
            .ConfigureAwait(false)
            ?? throw new PackResolutionException(
                $"CurseForge returned no file {fileId} for project {projectId}.");
        return body.Data ?? throw new PackResolutionException(
            $"CurseForge returned no file {fileId} for project {projectId}.");
    }

    // Whether one search hit advertises a file for the requested release and loader. The API already
    // filters, but a hit that reports no file index is kept: an absent summary is not proof that no
    // matching file exists.
    private static bool Matches(CurseForgeMod mod, string? minecraftVersion, int loaderType)
    {
        if (string.IsNullOrWhiteSpace(minecraftVersion) && loaderType == 0)
            return true;
        var indexes = mod.LatestFilesIndexes;
        if (indexes is null || indexes.Count == 0)
            return true;
        return indexes.Any(index =>
            (string.IsNullOrWhiteSpace(minecraftVersion)
                || string.Equals(index.GameVersion, minecraftVersion.Trim(), StringComparison.Ordinal))
            && (loaderType == 0 || index.ModLoader == loaderType));
    }

    private static bool Matches(CurseForgeFileData file, string? minecraftVersion, string? loader)
    {
        var versions = file.GameVersions ?? [];
        if (!string.IsNullOrWhiteSpace(minecraftVersion)
            && !versions.Contains(minecraftVersion.Trim(), StringComparer.Ordinal))
            return false;
        if (string.IsNullOrWhiteSpace(loader))
            return true;
        var accepted = LoaderTags(loader);
        return versions.Any(version => accepted.Contains(version));
    }

    // The file's game versions carry the loader as a display name ("Forge", "NeoForge", "Fabric");
    // the resolved version reports only that token, never the whole game-version list, so a pack's
    // exact loader is what the installer records rather than the file's unrelated release tags.
    private static IReadOnlyList<string> LoaderNames(CurseForgeFileData file, int loaderType)
    {
        var tags = LoaderTagsFor(loaderType);
        return tags.Count == 0
            ? []
            : tags.Where(tag => (file.GameVersions ?? [])
                    .Contains(tag, StringComparer.OrdinalIgnoreCase))
                .ToArray();
    }

    private static IReadOnlyList<string> LoaderTags(string loader)
    {
        var type = LoaderType(loader);
        return LoaderTagsFor(type);
    }

    private static IReadOnlyList<string> LoaderTagsFor(int loaderType) => loaderType switch
    {
        1 => ["Forge"],
        2 => ["Cauldron"],
        3 => ["LiteLoader"],
        4 => ["Fabric"],
        5 => ["Quilt"],
        6 => ["NeoForge"],
        _ => [],
    };

    // CurseForge's numeric loader enum, the same values its own clients send.
    private static int LoaderType(string? loader) => loader?.ToLowerInvariant() switch
    {
        "forge" => 1,
        "cauldron" => 2,
        "liteloader" => 3,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0,
    };

    private static bool TryCdnHttps(string? value, out Uri url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(parsed.UserInfo)
            && (parsed.Host.Equals(CdnSuffix, StringComparison.OrdinalIgnoreCase)
                || parsed.Host.EndsWith("." + CdnSuffix, StringComparison.OrdinalIgnoreCase)))
        {
            url = parsed;
            return true;
        }

        url = null!;
        return false;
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
        using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            sha1.AppendData(buffer, 0, read);
            md5.AppendData(buffer, 0, read);
        }
        return DigestMatches("sha1", sha1.GetHashAndReset(), hashes)
            && DigestMatches("md5", md5.GetHashAndReset(), hashes);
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

internal sealed record CurseForgeSearchResponse
{
    [JsonPropertyName("data")]
    public IReadOnlyList<CurseForgeMod>? Data { get; init; }
}

internal sealed record CurseForgeMod
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("summary")]
    public string? Summary { get; init; }

    [JsonPropertyName("downloadCount")]
    public long DownloadCount { get; init; }

    [JsonPropertyName("authors")]
    public IReadOnlyList<CurseForgeAuthor>? Authors { get; init; }

    [JsonPropertyName("logo")]
    public CurseForgeLogo? Logo { get; init; }

    [JsonPropertyName("latestFilesIndexes")]
    public IReadOnlyList<CurseForgeFileIndex>? LatestFilesIndexes { get; init; }
}

internal sealed record CurseForgeAuthor
{
    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

internal sealed record CurseForgeLogo
{
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    [JsonPropertyName("thumbnailUrl")]
    public string? ThumbnailUrl { get; init; }
}

internal sealed record CurseForgeFileIndex
{
    [JsonPropertyName("gameVersion")]
    public string? GameVersion { get; init; }

    [JsonPropertyName("modLoader")]
    public int ModLoader { get; init; }
}

internal sealed record CurseForgeFilesResponse
{
    [JsonPropertyName("data")]
    public IReadOnlyList<CurseForgeFileData>? Data { get; init; }
}

internal sealed record CurseForgeFileEnvelope
{
    [JsonPropertyName("data")]
    public CurseForgeFileData? Data { get; init; }
}

internal sealed record CurseForgeFileData
{
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("modId")]
    public int ModId { get; init; }

    [JsonPropertyName("displayName")]
    public string? DisplayName { get; init; }

    [JsonPropertyName("fileName")]
    public string? FileName { get; init; }

    [JsonPropertyName("fileDate")]
    public DateTimeOffset FileDate { get; init; }

    [JsonPropertyName("fileLength")]
    public long FileLength { get; init; }

    [JsonPropertyName("downloadUrl")]
    public string? DownloadUrl { get; init; }

    [JsonPropertyName("gameVersions")]
    public IReadOnlyList<string>? GameVersions { get; init; }

    [JsonPropertyName("hashes")]
    public IReadOnlyList<CurseForgeHash>? Hashes { get; init; }

    [JsonPropertyName("releaseType")]
    public int ReleaseType { get; init; }
}

internal sealed record CurseForgeHash
{
    [JsonPropertyName("value")]
    public string? Value { get; init; }

    [JsonPropertyName("algo")]
    public int Algo { get; init; }
}
