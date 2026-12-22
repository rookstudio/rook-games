using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Re.Eco.Hytale;

/// <summary>Reads the two public Hytale mod catalogs. Modifold is anonymous; CurseForge needs the
/// user's own key from <c>RL_HYTALE_CURSEFORGE_KEY</c> (or the host HTTP credential grant in a
/// guest). Every request names this client, bounds the response body and observes cancellation,
/// and no failure message ever repeats a key.</summary>
public sealed class HytaleCatalogClient
{
    /// <summary>The stable user agent this client sends to every catalog.</summary>
    public const string UserAgent = "rook-hytale/1.0";

    /// <summary>The setting that supplies the user's CurseForge key.</summary>
    public const string CurseForgeKeyVariable = "RL_HYTALE_CURSEFORGE_KEY";

    private const long MaxJsonBytes = 8 * 1024 * 1024;
    private const string ModifoldBase = HytaleCatalogEndpoints.ModifoldApi;
    private const string CurseForgeBase = HytaleCatalogEndpoints.CurseForgeApi;
    private const int CurseForgeGameId = 70216;
    private const int CurseForgePageSize = 50;

    private readonly HttpClient _http;
    private readonly string? _curseForgeKey;
    private readonly bool _curseForgeHostAuth;

    /// <summary>Creates a client over the host's HTTP transport. <paramref name="curseForgeKey"/>
    /// is the user's in-process key; <paramref name="curseForgeHostAuth"/> says the host injects
    /// the key header for the granted CurseForge origin and the guest must send none itself.</summary>
    public HytaleCatalogClient(
        HttpClient http,
        string? curseForgeKey = null,
        bool curseForgeHostAuth = false)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _curseForgeKey = string.IsNullOrWhiteSpace(curseForgeKey)
            ? null
            : curseForgeKey.Trim();
        _curseForgeHostAuth = curseForgeHostAuth;
    }

    /// <summary>The configured transport, kept internal so a caller can share its headers and
    /// proxy with the GameKit content fetcher.</summary>
    internal HttpClient Transport => _http;

    /// <summary>True when CurseForge can be used: the local key is configured or the host owns
    /// the credential grant for the CurseForge origin.</summary>
    public bool HasCurseForgeKey => _curseForgeKey is not null || _curseForgeHostAuth;

    /// <summary>Searches one catalog. The result is bounded to the requested page and never
    /// claims more pages than the provider reported.</summary>
    public async Task<HytaleCatalogSearch> SearchAsync(
        HytaleCatalogQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var source = Normalize(source: query.Source);
        var page = Math.Max(1, query.Page);
        var limit = Math.Clamp(query.Limit, 1, 100);
        return source switch
        {
            HytaleCatalogSources.Modifold => await SearchModifoldAsync(
                query, page, limit, ct).ConfigureAwait(false),
            _ => await SearchCurseForgeAsync(query, page, limit, ct).ConfigureAwait(false),
        };
    }

    /// <summary>Reads one project with its known files. A missing project is reported with the
    /// provider's HTTP status.</summary>
    public async Task<HytaleCatalogProject> GetProjectAsync(
        string source,
        string projectId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var normalized = Normalize(source);
        if (normalized == HytaleCatalogSources.Modifold)
        {
            using var document = await GetJsonAsync(
                $"{ModifoldBase}/projects/{Uri.EscapeDataString(projectId.Trim())}",
                "Modifold",
                ct).ConfigureAwait(false);
            var element = Unwrap(document.RootElement, "project");
            return ReadModifoldProject(element);
        }

        var key = CurseForgeRequestKey();
        var reference = await ResolveCurseForgeIdAsync(projectId.Trim(), key, ct)
            .ConfigureAwait(false);
        using var projectDocument = await GetJsonAsync(
            $"{CurseForgeBase}/v1/mods/{Uri.EscapeDataString(reference)}",
            "CurseForge",
            ct,
            key).ConfigureAwait(false);
        var project = ReadCurseForgeProject(Unwrap(projectDocument.RootElement, "data"));
        var files = await GetCurseForgeFilesAsync(project.Id, key, ct).ConfigureAwait(false);
        return project with { Files = files };
    }

    /// <summary>Reads every file a project publishes, bounded to ten provider pages.</summary>
    public async Task<IReadOnlyList<HytaleCatalogFile>> GetFilesAsync(
        string source,
        string projectId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        var normalized = Normalize(source);
        if (normalized == HytaleCatalogSources.Modifold)
        {
            var project = await GetProjectAsync(normalized, projectId, ct).ConfigureAwait(false);
            return project.Files;
        }

        var key = CurseForgeRequestKey();
        var reference = await ResolveCurseForgeIdAsync(projectId.Trim(), key, ct)
            .ConfigureAwait(false);
        return await GetCurseForgeFilesAsync(reference, key, ct).ConfigureAwait(false);
    }

    private async Task<HytaleCatalogSearch> SearchModifoldAsync(
        HytaleCatalogQuery query,
        int page,
        int limit,
        CancellationToken ct)
    {
        var url = new StringBuilder($"{ModifoldBase}/projects")
            .Append("?limit=").Append(limit.ToString(CultureInfo.InvariantCulture))
            .Append("&page=").Append(page.ToString(CultureInfo.InvariantCulture))
            .Append("&project_type=mod");
        if (!string.IsNullOrWhiteSpace(query.Sort))
            url.Append("&sort=").Append(Uri.EscapeDataString(query.Sort.Trim()));
        if (!string.IsNullOrWhiteSpace(query.Search))
            url.Append("&search=").Append(Uri.EscapeDataString(query.Search.Trim()));
        if (query.Tags is { Count: > 0 })
        {
            url.Append("&tags=").Append(Uri.EscapeDataString(
                string.Join(',', query.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)))));
        }

        using var document = await GetJsonAsync(url.ToString(), "Modifold", ct)
            .ConfigureAwait(false);
        var root = document.RootElement;
        if (!TryProperty(root, "projects", out _)
            && TryProperty(root, "data", out var wrapped))
        {
            root = wrapped;
        }
        var projects = new List<HytaleCatalogProject>();
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in root.EnumerateArray())
                projects.Add(ReadModifoldProject(item));
        }
        else if (TryProperty(root, "projects", out var items)
            && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
                projects.Add(ReadModifoldProject(item));
        }

        var current = page;
        var hasMore = projects.Count >= limit;
        if (TryProperty(root, "pagination", out var pagination))
        {
            current = Int(pagination, "current_page") ?? page;
            if (Bool(pagination, "has_more") is { } reported)
                hasMore = reported;
            else if (Int(pagination, "total_pages") is { } totalPages)
                hasMore = totalPages > current;
        }

        return new HytaleCatalogSearch(projects, current, hasMore);
    }

    /// <summary>A numeric CurseForge id is used directly; a slug is resolved by an exact-match
    /// search, because the files and project endpoints accept only numeric ids.</summary>
    private async Task<string> ResolveCurseForgeIdAsync(
        string reference,
        string? key,
        CancellationToken ct)
    {
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            return reference;
        var search = await SearchCurseForgeAsync(
            new HytaleCatalogQuery(
                HytaleCatalogSources.CurseForge,
                reference,
                Page: 1,
                Limit: 50),
            page: 1,
            limit: 50,
            ct).ConfigureAwait(false);
        var match = search.Projects.FirstOrDefault(project => string.Equals(
            project.Slug, reference, StringComparison.OrdinalIgnoreCase));
        return match?.Id
            ?? throw new HytaleCatalogException(
                $"No CurseForge project has the slug '{reference}'.", 404);
    }

    private async Task<HytaleCatalogSearch> SearchCurseForgeAsync(
        HytaleCatalogQuery query,
        int page,
        int limit,
        CancellationToken ct)
    {
        var key = CurseForgeRequestKey();
        var pageSize = Math.Min(limit, CurseForgePageSize);
        var index = (page - 1) * pageSize;
        var url = new StringBuilder($"{CurseForgeBase}/v1/mods/search")
            .Append("?gameId=").Append(CurseForgeGameId.ToString(CultureInfo.InvariantCulture))
            .Append("&sortField=").Append(SortField(query.Sort).ToString(CultureInfo.InvariantCulture))
            .Append("&sortOrder=desc")
            .Append("&pageSize=").Append(pageSize.ToString(CultureInfo.InvariantCulture))
            .Append("&index=").Append(index.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(query.Search))
            url.Append("&searchFilter=").Append(Uri.EscapeDataString(query.Search.Trim()));

        using var document = await GetJsonAsync(url.ToString(), "CurseForge", ct, key)
            .ConfigureAwait(false);
        var projects = new List<HytaleCatalogProject>();
        if (TryProperty(document.RootElement, "data", out var data)
            && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
                projects.Add(ReadCurseForgeProject(item));
        }

        var hasMore = false;
        if (TryProperty(document.RootElement, "pagination", out var pagination))
        {
            var resultCount = Int(pagination, "resultCount") ?? projects.Count;
            var totalCount = Int(pagination, "totalCount") ?? resultCount;
            hasMore = index + resultCount < totalCount;
        }

        return new HytaleCatalogSearch(projects, page, hasMore);
    }

    private async Task<IReadOnlyList<HytaleCatalogFile>> GetCurseForgeFilesAsync(
        string projectId,
        string? key,
        CancellationToken ct)
    {
        var files = new List<HytaleCatalogFile>();
        for (var index = 0; index < CurseForgePageSize * 10; index += CurseForgePageSize)
        {
            var url = $"{CurseForgeBase}/v1/mods/{Uri.EscapeDataString(projectId)}/files"
                + $"?pageSize={CurseForgePageSize}&index={index}";
            using var document = await GetJsonAsync(url, "CurseForge", ct, key)
                .ConfigureAwait(false);
            var pageFiles = new List<HytaleCatalogFile>();
            if (TryProperty(document.RootElement, "data", out var data)
                && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in data.EnumerateArray())
                    pageFiles.Add(ReadCurseForgeFile(item));
            }

            files.AddRange(pageFiles);
            if (pageFiles.Count < CurseForgePageSize)
                break;
            if (!TryProperty(document.RootElement, "pagination", out var pagination))
                break;
            var resultCount = Int(pagination, "resultCount") ?? pageFiles.Count;
            var totalCount = Int(pagination, "totalCount") ?? resultCount;
            if (index + resultCount >= totalCount)
                break;
        }

        return files;
    }

    private HytaleCatalogProject ReadModifoldProject(JsonElement element)
    {
        if (TryProperty(element, "project", out var wrapped))
            element = wrapped;
        var slug = Str(element, "slug") ?? Str(element, "id") ?? string.Empty;
        var id = Str(element, "id") ?? slug;
        var files = new List<HytaleCatalogFile>();
        if (TryProperty(element, "versions", out var versions)
            && versions.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in versions.EnumerateArray())
                files.Add(ReadModifoldFile(item));
        }
        else if (TryProperty(element, "latest_version", out var latest)
            && latest.ValueKind == JsonValueKind.Object)
        {
            files.Add(ReadModifoldFile(latest));
        }

        var owner = default(string);
        var ownerAvatar = default(string);
        if (TryProperty(element, "owner", out var ownerElement))
        {
            owner = Str(ownerElement, "username") ?? Str(ownerElement, "name");
            ownerAvatar = Str(ownerElement, "avatar");
        }

        return new HytaleCatalogProject(
            HytaleCatalogSources.Modifold,
            id,
            slug,
            Str(element, "title") ?? Str(element, "name") ?? slug,
            Str(element, "summary") ?? Str(element, "description") ?? string.Empty,
            Str(element, "icon_url"),
            Long(element, "downloads") ?? 0,
            Time(element, "updated_at"),
            Strings(element, "tags"),
            Strings(element, "game_versions"),
            owner,
            ownerAvatar,
            Gallery(element),
            files);
    }

    private static HytaleCatalogFile ReadModifoldFile(JsonElement element)
    {
        var id = Str(element, "id") ?? string.Empty;
        var fileName = Str(element, "file_name") ?? Str(element, "filename");
        var url = Str(element, "download_url") ?? Str(element, "file_url");
        if (string.IsNullOrWhiteSpace(url) && TryProperty(element, "primary_file", out var primary))
        {
            url = Str(primary, "url");
            fileName ??= Str(primary, "file_name") ?? Str(primary, "name");
        }

        if (string.IsNullOrWhiteSpace(url) && TryProperty(element, "files", out var files)
            && files.ValueKind == JsonValueKind.Array)
        {
            var selected = files.EnumerateArray().FirstOrDefault(item =>
                Bool(item, "primary") ?? false);
            if (selected.ValueKind == JsonValueKind.Object)
            {
                url = Str(selected, "url");
                fileName ??= Str(selected, "file_name") ?? Str(selected, "name");
            }
        }

        var dependencies = new List<HytaleCatalogDependency>();
        if (TryProperty(element, "dependencies", out var edges)
            && edges.ValueKind == JsonValueKind.Array)
        {
            foreach (var edge in edges.EnumerateArray())
                dependencies.Add(ReadModifoldDependency(edge));
        }

        return new HytaleCatalogFile(
            id,
            Str(element, "version_number") ?? Str(element, "version") ?? string.Empty,
            url,
            fileName,
            Long(element, "file_size") ?? Long(element, "size") ?? 0,
            Time(element, "created_at"),
            Str(element, "release_channel") ?? "release",
            Strings(element, "game_versions"),
            Long(element, "downloads") ?? 0,
            dependencies)
        {
            Sha256 = Hash(element, "sha256", "sha-256"),
        };
    }

    private static HytaleCatalogDependency ReadModifoldDependency(JsonElement element)
    {
        var kind = (Str(element, "dependency_type") ?? "required").Trim().ToLowerInvariant();
        return new HytaleCatalogDependency(
            Str(element, "project_id") ?? string.Empty,
            Str(element, "version_id"),
            kind switch
            {
                "optional" => HytaleDependencyKind.Optional,
                "incompatible" => HytaleDependencyKind.Incompatible,
                "embedded" => HytaleDependencyKind.Embedded,
                _ => HytaleDependencyKind.Required,
            },
            Str(element, "project_slug"),
            Str(element, "project_title"),
            Str(element, "project_icon_url"),
            Str(element, "version_number"));
    }

    private static HytaleCatalogProject ReadCurseForgeProject(JsonElement element)
    {
        if (TryProperty(element, "mod", out var wrapped))
            element = wrapped;
        var id = Str(element, "id") ?? string.Empty;
        var slug = Str(element, "slug") ?? id;
        var files = new List<HytaleCatalogFile>();
        if (TryProperty(element, "latestFiles", out var latest)
            && latest.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in latest.EnumerateArray())
                files.Add(ReadCurseForgeFile(item));
        }

        var owner = default(string);
        if (TryProperty(element, "authors", out var authors)
            && authors.ValueKind == JsonValueKind.Array)
        {
            var first = authors.EnumerateArray().FirstOrDefault();
            if (first.ValueKind == JsonValueKind.Object)
                owner = Str(first, "name");
        }

        var gallery = new List<string>();
        if (TryProperty(element, "screenshots", out var screenshots)
            && screenshots.ValueKind == JsonValueKind.Array)
        {
            gallery.AddRange(screenshots.EnumerateArray()
                .Select(item => Str(item, "url") ?? Str(item, "thumbnailUrl"))
                .Where(url => !string.IsNullOrWhiteSpace(url))
                .Select(url => url!));
        }

        return new HytaleCatalogProject(
            HytaleCatalogSources.CurseForge,
            id,
            slug,
            Str(element, "name") ?? slug,
            Str(element, "summary") ?? string.Empty,
            Nested(element, "logo", "url") ?? Str(element, "logoUrl"),
            Long(element, "downloadCount") ?? 0,
            Time(element, "dateModified"),
            Strings(element, "categories"),
            Strings(element, "gameVersions"),
            owner,
            null,
            gallery,
            files);
    }

    private static HytaleCatalogFile ReadCurseForgeFile(JsonElement element)
    {
        var id = Str(element, "id") ?? string.Empty;
        var fileName = Str(element, "fileName");
        var dependencies = new List<HytaleCatalogDependency>();
        if (TryProperty(element, "dependencies", out var edges)
            && edges.ValueKind == JsonValueKind.Array)
        {
            foreach (var edge in edges.EnumerateArray())
            {
                var relation = Int(edge, "relationType") ?? 2;
                dependencies.Add(new HytaleCatalogDependency(
                    Str(edge, "modId") ?? string.Empty,
                    null,
                    relation switch
                    {
                        3 => HytaleDependencyKind.Required,
                        2 or 4 => HytaleDependencyKind.Optional,
                        5 => HytaleDependencyKind.Incompatible,
                        _ => HytaleDependencyKind.Embedded,
                    }));
            }
        }

        var download = Str(element, "downloadUrl");
        if (string.IsNullOrWhiteSpace(download)
            && long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
            && !string.IsNullOrWhiteSpace(fileName))
        {
            download = $"https://edge.forgecdn.net/files/{numeric / 1000}/"
                + $"{numeric % 1000}/{Uri.EscapeDataString(fileName)}";
        }

        return new HytaleCatalogFile(
            id,
            Str(element, "displayName") ?? fileName ?? id,
            download,
            fileName,
            Long(element, "fileLength") ?? 0,
            Time(element, "fileDate"),
            (Int(element, "releaseType") ?? 1) switch
            {
                2 => "beta",
                3 => "alpha",
                _ => "release",
            },
            Strings(element, "gameVersions"),
            Long(element, "downloadCount") ?? 0,
            dependencies)
        {
            Sha256 = Hash(element, "sha256", "sha-256"),
            Sha1 = Hash(element, "1", "sha1", "sha-1"),
        };
    }

    /// <summary>Reads one digest by its CurseForge <c>HashAlgo</c> number or a provider name.
    /// <c>1</c> is SHA-1 and <c>2</c> is MD5, which this launcher does not verify.</summary>
    private static string? Hash(JsonElement element, params string[] algorithms)
    {
        if (!TryProperty(element, "hashes", out var hashes))
            return null;
        if (hashes.ValueKind == JsonValueKind.Object)
        {
            foreach (var algorithm in algorithms)
            {
                if (TryProperty(hashes, algorithm, out var named)
                    && named.ValueKind == JsonValueKind.String)
                {
                    return named.GetString()?.Trim().ToLowerInvariant();
                }
            }

            return null;
        }

        if (hashes.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var hash in hashes.EnumerateArray())
        {
            var algorithm = Str(hash, "algo") ?? Str(hash, "algorithm");
            if (algorithm is null
                || !algorithms.Contains(algorithm.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = Str(hash, "value");
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim().ToLowerInvariant();
        }

        return null;
    }

    private static IReadOnlyList<string> Gallery(JsonElement element)
    {
        if (!TryProperty(element, "gallery", out var gallery)
            || gallery.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return gallery.EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.String
                ? item.GetString()
                : Str(item, "url") ?? Str(item, "raw_url"))
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url!)
            .ToArray();
    }

    private static IReadOnlyList<string> Strings(JsonElement element, string name)
    {
        if (!TryProperty(element, name, out var values))
            return [];
        if (values.ValueKind == JsonValueKind.String)
        {
            var single = values.GetString();
            return string.IsNullOrWhiteSpace(single) ? [] : [single];
        }

        if (values.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<string>();
        foreach (var item in values.EnumerateArray())
        {
            var value = item.ValueKind == JsonValueKind.String
                ? item.GetString()
                : Str(item, "name") ?? Str(item, "title") ?? Str(item, "version");
            if (!string.IsNullOrWhiteSpace(value))
                result.Add(value.Trim());
        }

        return result;
    }

    private async Task<JsonDocument> GetJsonAsync(
        string url,
        string label,
        CancellationToken ct,
        string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (key is not null)
            request.Headers.TryAddWithoutValidation("x-api-key", key);
        using var response = await SendAsync(request, label, ct).ConfigureAwait(false);
        return await ReadBoundedAsync(response, label, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        string label,
        CancellationToken ct)
    {
        var response = await _http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
            return response;
        var status = (int)response.StatusCode;
        response.Dispose();
        if (string.Equals(label, "CurseForge", StringComparison.Ordinal)
            && status is 401 or 403)
        {
            throw new HytaleCatalogException(
                "CurseForge rejected the request as unauthenticated. Set "
                + $"{CurseForgeKeyVariable} for an in-process module or enable the host credential "
                + "grant, or use the Modifold catalog.",
                status);
        }
        throw new HytaleCatalogException(
            $"{label} returned HTTP {status.ToString(CultureInfo.InvariantCulture)}.", status);
    }

    private static async Task<JsonDocument> ReadBoundedAsync(
        HttpResponseMessage response,
        string label,
        CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct)
            .ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxJsonBytes)
            {
                throw new HytaleCatalogException(
                    $"{label} returned more than the 8 MiB catalog limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        try
        {
            return await JsonDocument.ParseAsync(buffer, cancellationToken: ct)
                .ConfigureAwait(false);
        }
        catch (JsonException exception)
        {
            throw new HytaleCatalogException(
                $"{label} returned malformed JSON.", null, exception);
        }
    }

    private string? CurseForgeRequestKey()
    {
        if (_curseForgeKey is not null)
            return _curseForgeKey;
        if (_curseForgeHostAuth)
            return null;
        throw new HytaleException(
            "CurseForge needs an API key. Set RL_HYTALE_CURSEFORGE_KEY "
            + "or use the Modifold catalog, which needs none.");
    }

    private static string Normalize(string? source) =>
        HytaleCatalogSources.TryNormalize(source, out var normalized)
            ? normalized
            : throw new HytaleException(
                $"Unknown catalog '{source}'. Use {HytaleCatalogSources.Modifold} or "
                + $"{HytaleCatalogSources.CurseForge}.");

    private static int SortField(string? sort) => sort?.Trim().ToLowerInvariant() switch
    {
        "name" => 4,
        "updated" or "modified" => 3,
        "created" or "newest" => 11,
        _ => 2,
    };

    private static JsonElement Unwrap(JsonElement element, string name) =>
        TryProperty(element, name, out var inner) ? inner : element;

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? Str(JsonElement element, string name)
    {
        if (!TryProperty(element, name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }

    private static string? Nested(JsonElement element, string name, string child) =>
        TryProperty(element, name, out var nested) ? Str(nested, child) : null;

    private static long? Long(JsonElement element, string name)
    {
        if (!TryProperty(element, name, out var value))
            return null;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
            return number;
        return value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var parsed)
            ? parsed
            : null;
    }

    private static int? Int(JsonElement element, string name) =>
        (int?)Long(element, name);

    private static bool? Bool(JsonElement element, string name)
    {
        if (!TryProperty(element, name, out var value))
            return null;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static DateTimeOffset? Time(JsonElement element, string name)
    {
        var text = Str(element, name);
        return DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }
}
