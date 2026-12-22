using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ReLib.Mods.Providers.CurseForge;

namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>One CurseForge mod listing returned by the catalogue search endpoint.</summary>
internal sealed record CurseForgeModHit(int ProjectId, string Name, string Description);

/// <summary>Minimal key-aware CurseForge API transport for the Minecraft ecosystem. A configured
/// key is sent as <c>x-api-key</c>; in the guest sandbox the host credential grant injects that
/// header for the granted CurseForge origin, so no key value crosses into module code.</summary>
internal sealed class CurseForgeApiClient
{
    internal const string BaseUrl = "https://api.curseforge.com/v1/";
    private const int MinecraftGameId = 432;
    private const int PageSize = 50;
    private const string ProviderName = "curseforge";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly string[] LoaderNames =
        ["forge", "cauldron", "liteloader", "fabric", "quilt", "neoforge", "bukkit", "spigot", "sponge", "modloader"];

    private readonly string? _apiKey;
    private readonly HttpClient _http;

    public CurseForgeApiClient(string? apiKey, HttpClient http)
    {
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey;
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<IReadOnlyList<CurseForgeModHit>> SearchAsync(
        string query,
        int limit,
        int offset,
        string? minecraftVersion,
        string? loader,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 50);
        offset = Math.Clamp(offset, 0, 10_000 - limit);
        var url = $"{BaseUrl}mods/search?gameId={MinecraftGameId}"
            + $"&searchFilter={Uri.EscapeDataString(query)}"
            + $"&pageSize={limit}&index={offset}";
        if (!string.IsNullOrWhiteSpace(minecraftVersion))
            url += $"&gameVersion={Uri.EscapeDataString(minecraftVersion)}";
        var loaderType = LoaderType(loader);
        if (loaderType != 0)
            url += $"&modLoaderType={loaderType}";
        var body = await GetJsonAsync<CurseForgeSearchResponse>(url, ct).ConfigureAwait(false);
        return (body?.Data ?? [])
            .Where(mod => mod.Id > 0 && mod.IsAvailable != false)
            .Select(mod => new CurseForgeModHit(
                mod.Id,
                mod.Name ?? mod.Slug ?? mod.Id.ToString(CultureInfo.InvariantCulture),
                mod.Summary ?? string.Empty))
            .ToArray();
    }

    public async Task<CurseForgeFileMetadata?> GetFileMetadataAsync(
        int projectId,
        int fileId,
        CancellationToken ct = default)
    {
        CurseForgeFileDto? file;
        try
        {
            var body = await GetJsonAsync<CurseForgeFileResponse>(
                    $"{BaseUrl}mods/{projectId}/files/{fileId}", ct)
                .ConfigureAwait(false);
            file = body?.Data;
        }
        catch (CurseForgeApiException exception) when (exception.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
        if (file is null)
            return null;
        var project = await TryGetProjectAsync(projectId, ct).ConfigureAwait(false);
        return MapFileMetadata(file, project, projectId);
    }

    public async Task<IReadOnlyList<CurseForgeFileMetadata>> GetFileMetadataListAsync(
        int projectId,
        CancellationToken ct = default)
    {
        var files = new List<CurseForgeFileDto>();
        string? lastPageFirst = null;
        try
        {
            for (var offset = 0; ; offset += PageSize)
            {
                var url = $"{BaseUrl}mods/{projectId}/files?pageSize={PageSize}&index={offset}";
                var body = await GetJsonAsync<CurseForgeFilesResponse>(url, ct).ConfigureAwait(false);
                if (body?.Data is not { Count: > 0 } page)
                    break;
                var pageFirst = page[0].Id.ToString(CultureInfo.InvariantCulture);
                if (pageFirst == lastPageFirst)
                    break;
                lastPageFirst = pageFirst;
                files.AddRange(page);
                if (page.Count < PageSize)
                    break;
            }
        }
        catch (CurseForgeApiException exception) when (exception.Status == HttpStatusCode.NotFound)
        {
            return [];
        }
        if (files.Count == 0)
            return [];
        var project = await TryGetProjectAsync(projectId, ct).ConfigureAwait(false);
        return files.Select(file => MapFileMetadata(file, project, projectId)).ToArray();
    }

    private async Task<CurseForgeProjectDto?> TryGetProjectAsync(
        int projectId,
        CancellationToken ct)
    {
        try
        {
            var body = await GetJsonAsync<CurseForgeProjectResponse>(
                    $"{BaseUrl}mods/{projectId}", ct)
                .ConfigureAwait(false);
            return body?.Data;
        }
        catch (CurseForgeApiException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<T?> GetJsonAsync<T>(string url, CancellationToken ct)
    {
        if (!url.StartsWith(BaseUrl, StringComparison.Ordinal))
            throw new InvalidOperationException("The CurseForge client refused a non-CurseForge address.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (_apiKey is not null)
            request.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = response.StatusCode;
            throw new CurseForgeApiException(
                status,
                status switch
                {
                    HttpStatusCode.NotFound => "CurseForge has no such resource.",
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                        "CurseForge refused the API key; check RELIB_CURSEFORGE_API_KEY.",
                    _ => $"CurseForge answered {(int)status}.",
                });
        }
        return await response.Content.ReadFromJsonAsync<T>(Json, ct).ConfigureAwait(false);
    }

    private static CurseForgeFileMetadata MapFileMetadata(
        CurseForgeFileDto file,
        CurseForgeProjectDto? project,
        int requestedProjectId)
    {
        var facets = file.GameVersions ?? [];
        var loaders = facets
            .Where(facet => LoaderNames.Contains(facet.ToLowerInvariant(), StringComparer.Ordinal))
            .Select(facet => facet.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var gameVersions = facets
            .Where(facet => !LoaderNames.Contains(facet.ToLowerInvariant(), StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var projectId = file.ModId > 0 ? file.ModId : requestedProjectId;
        return new CurseForgeFileMetadata
        {
            ProjectId = projectId,
            FileId = file.Id,
            FileName = file.FileName ?? string.Empty,
            DisplayName = string.IsNullOrWhiteSpace(file.DisplayName)
                ? file.FileName ?? string.Empty
                : file.DisplayName,
            ExactSize = file.FileLength,
            Hashes = MapHashes(file.Hashes),
            DownloadUrl = file.DownloadUrl,
            ProvenanceUrl = $"{BaseUrl}mods/{projectId}/files/{file.Id}",
            ClassId = project?.ClassId,
            GameVersions = gameVersions,
            Loaders = loaders,
            Dependencies = (file.Dependencies ?? [])
                .Select(dependency => new CurseForgeFileDependency(
                    dependency.ModId, dependency.RelationType))
                .ToArray(),
            PublishedAt = file.FileDate,
        };
    }

    private static IReadOnlyDictionary<string, string> MapHashes(
        IReadOnlyList<CurseForgeHashDto>? hashes)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var sha1 = hashes?.FirstOrDefault(hash =>
            hash.Algo == 1 && !string.IsNullOrWhiteSpace(hash.Value));
        if (sha1 is not null)
            result["sha1"] = sha1.Value!.ToLowerInvariant();
        var sha256 = hashes?.FirstOrDefault(hash =>
            hash.Algo == 2 && hash.Value is { Length: 64 });
        if (sha256 is not null)
            result["sha256"] = sha256.Value!.ToLowerInvariant();
        return result;
    }

    private static int LoaderType(string? loader) => loader?.ToLowerInvariant() switch
    {
        "forge" => 1,
        "cauldron" => 2,
        "liteloader" => 3,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        "bukkit" => 7,
        "spigot" => 8,
        "sponge" => 9,
        "modloader" => 10,
        _ => 0,
    };

    internal sealed class CurseForgeApiException(HttpStatusCode status, string message)
        : Exception(message)
    {
        public HttpStatusCode Status { get; } = status;
    }

    private sealed record CurseForgeSearchResponse
    {
        [JsonPropertyName("data")]
        public IReadOnlyList<CurseForgeModDto>? Data { get; init; }
    }

    private sealed record CurseForgeProjectResponse
    {
        [JsonPropertyName("data")]
        public CurseForgeProjectDto? Data { get; init; }
    }

    private sealed record CurseForgeFilesResponse
    {
        [JsonPropertyName("data")]
        public IReadOnlyList<CurseForgeFileDto>? Data { get; init; }
    }

    private sealed record CurseForgeFileResponse
    {
        [JsonPropertyName("data")]
        public CurseForgeFileDto? Data { get; init; }
    }

    private sealed record CurseForgeModDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("slug")]
        public string? Slug { get; init; }

        [JsonPropertyName("summary")]
        public string? Summary { get; init; }

        [JsonPropertyName("isAvailable")]
        public bool? IsAvailable { get; init; }
    }

    private sealed record CurseForgeProjectDto
    {
        [JsonPropertyName("id")]
        public int Id { get; init; }

        [JsonPropertyName("classId")]
        public int? ClassId { get; init; }
    }

    private sealed record CurseForgeFileDto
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
        public DateTime FileDate { get; init; }

        [JsonPropertyName("fileLength")]
        public long FileLength { get; init; }

        [JsonPropertyName("downloadUrl")]
        public string? DownloadUrl { get; init; }

        [JsonPropertyName("gameVersions")]
        public IReadOnlyList<string>? GameVersions { get; init; }

        [JsonPropertyName("hashes")]
        public IReadOnlyList<CurseForgeHashDto>? Hashes { get; init; }

        [JsonPropertyName("dependencies")]
        public IReadOnlyList<CurseForgeDependencyDto>? Dependencies { get; init; }
    }

    private sealed record CurseForgeDependencyDto
    {
        [JsonPropertyName("modId")]
        public int ModId { get; init; }

        [JsonPropertyName("relationType")]
        public int RelationType { get; init; }
    }

    private sealed record CurseForgeHashDto
    {
        [JsonPropertyName("value")]
        public string? Value { get; init; }

        [JsonPropertyName("algo")]
        public int Algo { get; init; }
    }
}
