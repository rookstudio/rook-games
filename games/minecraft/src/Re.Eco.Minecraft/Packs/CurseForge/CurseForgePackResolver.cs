using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>Resolves a CurseForge pack file through the published CurseForge API, keyed as the same
/// deployment-configured secret the CurseForge mod provider uses. One file is one API read of
/// <c>mods/{modId}/files/{fileId}</c>, mapping the file's published SHA-1/SHA-256, exact size and name,
/// and refusing a file whose author opted out of third-party distribution (the API withholds its
/// download URL) rather than installing it on trust. The owning project's class id decides where the
/// file lands, so a mod, a resource pack and a shader pack each reach the directory the loader reads.</summary>
internal sealed class CurseForgePackResolver : ICurseForgePackResolver
{
    private const string BaseUrl = "https://api.curseforge.com/v1/";

    // CurseForge stamps a file's hashes with a numeric algorithm: 1 is SHA-1, 2 is SHA-256.
    private const int Sha1Algo = 1;
    private const int Sha256Algo = 2;

    private readonly string _apiKey;
    private readonly HttpClient _http;

    public CurseForgePackResolver(string apiKey, HttpClient http)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _apiKey = apiKey;
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<CurseForgePackFile?> ResolveAsync(
        int projectId, int fileId, CancellationToken ct)
    {
        var file = await GetAsync<CfFileResponse>(
            BaseUrl + $"mods/{projectId}/files/{fileId}", ct).ConfigureAwait(false);
        if (file?.Data is not { } data)
            throw new PackResolutionException(
                $"CurseForge file {fileId} of project {projectId} was not found.");

        // No governed download URL means the author opted this file out of third-party distribution;
        // it is refused here so the caller records a conflict rather than installing it on trust.
        if (string.IsNullOrWhiteSpace(data.DownloadUrl)
            || !Uri.TryCreate(data.DownloadUrl, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(url.UserInfo))
            return null;

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var hash in data.Hashes ?? [])
        {
            if (hash.Algo == Sha1Algo && !string.IsNullOrWhiteSpace(hash.Value))
                hashes["sha1"] = hash.Value.ToLowerInvariant();
            else if (hash.Algo == Sha256Algo && !string.IsNullOrWhiteSpace(hash.Value))
                hashes["sha256"] = hash.Value.ToLowerInvariant();
        }

        // The owning project's class id is not on the file, so it is read once from the project. A
        // failure to read it is not fatal: the file still installs, defaulting to the mods directory.
        int? classId = null;
        if (string.IsNullOrWhiteSpace(data.FileName))
            throw new PackResolutionException(
                $"CurseForge file {fileId} publishes no file name to install under.");
        var mod = await GetAsync<CfModResponse>(
            BaseUrl + $"mods/{projectId}", ct).ConfigureAwait(false);
        if (mod?.Data is { } modData)
            classId = modData.ClassId;

        return new CurseForgePackFile(data.FileName, url, hashes, data.FileLength, classId);
    }

    private async Task<T?> GetAsync<T>(string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return default;
        if (!response.IsSuccessStatusCode)
            throw new PackResolutionException(
                $"The CurseForge API answered {(int)response.StatusCode} for '{url}'.");
        return await response.Content.ReadFromJsonAsync<T>(ct).ConfigureAwait(false);
    }

    private sealed record CfFileResponse(
        [property: JsonPropertyName("data")] CfFileData? Data);

    private sealed record CfFileData(
        [property: JsonPropertyName("fileName")] string? FileName,
        [property: JsonPropertyName("fileLength")] long FileLength,
        [property: JsonPropertyName("downloadUrl")] string? DownloadUrl,
        [property: JsonPropertyName("hashes")] IReadOnlyList<CfHash>? Hashes);

    private sealed record CfHash(
        [property: JsonPropertyName("value")] string Value,
        [property: JsonPropertyName("algo")] int Algo);

    private sealed record CfModResponse(
        [property: JsonPropertyName("data")] CfModData? Data);

    private sealed record CfModData(
        [property: JsonPropertyName("classId")] int? ClassId);
}
