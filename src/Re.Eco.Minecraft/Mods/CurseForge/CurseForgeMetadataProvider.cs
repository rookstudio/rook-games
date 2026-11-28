using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Mods.CurseForge;

/// <summary>Reads CurseForge's mod API into Eco's own governed <see cref="ModArtifact"/> surface,
/// exactly as the Modrinth provider does for its API: exact byte size, a published digest, a
/// credential-free HTTPS download and provenance URL, and a typed dependency list. The API key is a
/// per-request <c>X-Api-Key</c> header so it never becomes a default on the shared transport and so
/// never rides a request to Mojang or Modrinth; the artifact download itself is keyless.
///
/// <para>A file CurseForge will not let a third-party client download — its author opted out, so the
/// API withholds the download URL — cannot become a governed artifact and is skipped rather than
/// pinned on trust, the same refusal the planner makes for any file without a credential-free HTTPS
/// URL. CurseForge's ecosystem is mostly Forge and NeoForge, so this provider delivers little until
/// those loaders install; it is wired now so it needs no further work when they do.</para></summary>
internal sealed class CurseForgeMetadataProvider : IModMetadataProvider
{
    // CurseForge's Minecraft game id and its loader-type enumeration, from the published API.
    private const int MinecraftGameId = 432;
    private const string BaseUrl = "https://api.curseforge.com/v1/";

    // CurseForge stamps a file's hashes with a numeric algorithm: 1 is SHA-1, 2 is SHA-256.
    private const int Sha1Algo = 1;
    private const int Sha256Algo = 2;

    // A file's relationType to another project. 3 is a hard requirement, 5 an incompatibility;
    // everything else is optional for closure purposes (an embedded library, a tool, an include).
    private const int RequiredRelation = 3;
    private const int IncompatibleRelation = 5;

    // The loader names CurseForge mixes into a file's gameVersions list beside the Minecraft
    // versions; anything here is a loader facet, anything else is treated as a game version.
    private static readonly IReadOnlyDictionary<string, string> LoaderNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["forge"] = "forge",
            ["fabric"] = "fabric",
            ["quilt"] = "quilt",
            ["neoforge"] = "neoforge",
            ["liteloader"] = "liteloader",
        };

    private readonly string _apiKey;
    private readonly HttpClient _http;

    public CurseForgeMetadataProvider(string apiKey, HttpClient http)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _apiKey = apiKey;
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public string Provider => "curseforge";

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var url = BaseUrl + "mods/search?gameId=" + MinecraftGameId
            + "&searchFilter=" + Uri.EscapeDataString(query)
            + "&gameVersion=" + Uri.EscapeDataString(minecraftVersion)
            + "&modLoaderType=" + LoaderType(loader)
            + "&pageSize=20&sortField=6&sortOrder=desc";
        var response = await GetAsync<CfSearch>(url, ct).ConfigureAwait(false);
        return (response?.Data ?? [])
            .Where(mod => mod.IsAvailable)
            .Select(mod => new ModSearchHit(
                Provider, mod.Id.ToString(), mod.Name, mod.Summary))
            .ToArray();
    }

    public async Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
        string projectId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (!int.TryParse(projectId, out var modId))
            throw new ModResolutionException(
                $"CurseForge project id '{projectId}' is not the numeric id the API addresses mods by.");

        var artifacts = new List<ModArtifact>();
        var index = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var url = BaseUrl + $"mods/{modId}/files?pageSize=50&index={index}";
            var page = await GetAsync<CfFiles>(url, ct).ConfigureAwait(false);
            var files = page?.Data ?? [];
            foreach (var file in files)
            {
                var artifact = Map(projectId, file);
                if (artifact is not null)
                    artifacts.Add(artifact);
            }

            // The API caps a page at 50 and index + pageSize at 10000; a short page is the last, and
            // the ceiling bounds a project with an implausible number of files rather than loop.
            if (files.Count < 50 || index >= 9950)
                break;
            index += 50;
        }

        return artifacts;
    }

    private static ModArtifact? Map(string projectId, CfFile file)
    {
        // No governed download URL means the author opted this file out of third-party
        // distribution; it is skipped, exactly as a Modrinth version with no file url is.
        if (string.IsNullOrWhiteSpace(file.DownloadUrl)
            || !Uri.TryCreate(file.DownloadUrl, UriKind.Absolute, out var downloadUrl))
            return null;
        if (!Uri.TryCreate(
                $"{BaseUrl}mods/{file.ModId}/files/{file.Id}", UriKind.Absolute, out var provenanceUrl))
            return null;

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var hash in file.Hashes ?? [])
        {
            if (hash.Algo == Sha1Algo && !string.IsNullOrWhiteSpace(hash.Value))
                hashes["sha1"] = hash.Value.ToLowerInvariant();
            else if (hash.Algo == Sha256Algo && !string.IsNullOrWhiteSpace(hash.Value))
                hashes["sha256"] = hash.Value.ToLowerInvariant();
        }

        var mcVersions = new List<string>();
        var loaders = new List<string>();
        foreach (var facet in file.GameVersions ?? [])
        {
            if (LoaderNames.TryGetValue(facet, out var loader))
                loaders.Add(loader);
            else
                mcVersions.Add(facet);
        }

        var dependencies = new List<ModDependency>();
        var closureKnown = true;
        foreach (var dependency in file.Dependencies ?? [])
        {
            var relation = dependency.RelationType switch
            {
                RequiredRelation => (ModRelation?)ModRelation.Required,
                IncompatibleRelation => ModRelation.Conflicts,
                // Embedded library, optional dependency, tool, include — none block a safe closure.
                1 or 2 or 4 or 6 => ModRelation.Optional,
                _ => null,
            };
            if (relation is null)
            {
                closureKnown = false;
                continue;
            }
            if (dependency.ModId <= 0)
            {
                if (relation == ModRelation.Required)
                    closureKnown = false;
                continue;
            }
            dependencies.Add(new ModDependency(
                "curseforge", dependency.ModId.ToString(), relation.Value));
        }

        return new ModArtifact(
            Provider: "curseforge",
            ProjectId: projectId,
            FileId: file.Id.ToString(),
            Version: file.DisplayName,
            DownloadUrl: downloadUrl,
            ProvenanceUrl: provenanceUrl,
            Hashes: hashes,
            ExactSize: file.FileLength,
            FileName: file.FileName,
            Compatibility: new ModCompatibility(mcVersions, loaders),
            Dependencies: dependencies,
            Rank: file.FileDate.Ticks,
            DependencyClosureKnown: closureKnown);
    }

    private static int LoaderType(string loader) => loader.ToLowerInvariant() switch
    {
        "forge" => 1,
        "liteloader" => 3,
        "fabric" => 4,
        "quilt" => 5,
        "neoforge" => 6,
        _ => 0,
    };

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return default;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false);
    }

    private sealed record CfSearch(
        [property: JsonPropertyName("data")] IReadOnlyList<CfMod> Data);

    private sealed record CfMod(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("summary")] string? Summary,
        [property: JsonPropertyName("isAvailable")] bool IsAvailable);

    private sealed record CfFiles(
        [property: JsonPropertyName("data")] IReadOnlyList<CfFile> Data);

    private sealed record CfFile(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("modId")] int ModId,
        [property: JsonPropertyName("displayName")] string DisplayName,
        [property: JsonPropertyName("fileName")] string FileName,
        [property: JsonPropertyName("fileDate")] DateTimeOffset FileDate,
        [property: JsonPropertyName("fileLength")] long FileLength,
        [property: JsonPropertyName("downloadUrl")] string? DownloadUrl,
        [property: JsonPropertyName("gameVersions")] IReadOnlyList<string>? GameVersions,
        [property: JsonPropertyName("hashes")] IReadOnlyList<CfHash>? Hashes,
        [property: JsonPropertyName("dependencies")] IReadOnlyList<CfDependency>? Dependencies);

    private sealed record CfHash(
        [property: JsonPropertyName("value")] string Value,
        [property: JsonPropertyName("algo")] int Algo);

    private sealed record CfDependency(
        [property: JsonPropertyName("modId")] int ModId,
        [property: JsonPropertyName("relationType")] int RelationType);
}
