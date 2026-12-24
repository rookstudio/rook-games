using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>A parsed Deep Rock Galactic mod.io catalogue link. The fragment may pin the mod or one
/// of its files (<c>#2500275/5435864</c>), which is the form the mod.io file list uses.</summary>
public sealed record DrgModIoLink(string NameId, long? ModId, long? FileId)
{
    /// <summary>The mod.io game id for Deep Rock Galactic.</summary>
    public const long GameId = 2475;

    private const string PageRoot = "https://mod.io/g/drg/m/";

    /// <summary>The link stored on a profile entry so a later update can resolve it again.</summary>
    public string PageUrl => FileId is { } fileId && ModId is { } modId
        ? $"{PageRoot}{NameId}#{modId.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
          + $"/{fileId.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
        : $"{PageRoot}{NameId}";

    /// <summary>Parses <c>https://mod.io/g/drg/m/&lt;slug&gt;</c> with an optional
    /// <c>#&lt;mod id&gt;[/&lt;file id&gt;]</c> fragment. Other fragments (for example
    /// <c>#description</c>) are ignored. A scheme-less <c>mod.io/...</c> value is accepted too.</summary>
    public static bool TryParse(string? value, out DrgModIoLink link)
    {
        link = null!;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var text = value.Trim();
        if (text.StartsWith("mod.io/", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("www.mod.io/", StringComparison.OrdinalIgnoreCase))
        {
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !IsHost(uri))
        {
            return false;
        }
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 4
            || !string.Equals(segments[0], "g", StringComparison.Ordinal)
            || !string.Equals(segments[1], "drg", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[2], "m", StringComparison.Ordinal))
        {
            return false;
        }
        var nameId = segments[3];
        if (nameId.Length == 0 || nameId.Length > 120)
            return false;
        long? modId = null;
        long? fileId = null;
        var fragment = uri.Fragment.TrimStart('#');
        if (fragment.Length > 0)
        {
            var parts = fragment.Split('/');
            if (parts.Length <= 2
                && parts.All(part => part.Length > 0 && part.All(char.IsAsciiDigit))
                && long.TryParse(parts[0], out var parsedMod))
            {
                modId = parsedMod;
                if (parts.Length == 2 && long.TryParse(parts[1], out var parsedFile))
                    fileId = parsedFile;
            }
        }
        link = new DrgModIoLink(nameId, modId, fileId);
        return true;
    }

    /// <summary>True when the URI points at mod.io, whatever its path.</summary>
    public static bool IsHost(Uri uri) =>
        string.Equals(uri.Host, "mod.io", StringComparison.OrdinalIgnoreCase)
        || string.Equals(uri.Host, "www.mod.io", StringComparison.OrdinalIgnoreCase);

    /// <summary>Normalizes a published mod.io DRG project page URL to its HTTPS base URL. Values
    /// that are not a mod.io DRG mod page are refused rather than passed through.</summary>
    internal static string? CanonicalProjectUrl(string? value)
    {
        if (!TryParse(value, out var link))
            return null;
        var candidate = new DrgModIoLink(link.NameId, null, null).PageUrl;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !IsHost(uri)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            return null;
        }
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 4
            || !string.Equals(segments[0], "g", StringComparison.Ordinal)
            || !string.Equals(segments[1], "drg", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[2], "m", StringComparison.Ordinal))
        {
            return null;
        }
        return uri.GetLeftPart(UriPartial.Path);
    }
}

/// <summary>One downloadable mod.io file and the catalogue page that resolves it.</summary>
public sealed record DrgModIoFile(
    long ModId,
    string NameId,
    string Name,
    long FileId,
    string FileName,
    long Size,
    string DownloadUrl,
    string PageUrl,
    string? Version = null,
    string? Md5 = null)
{
    /// <summary>The published approval category normalized from the mod's mod.io tags.</summary>
    public DrgModApproval Approval { get; init; }

    /// <summary>The mod summary shown in the catalogue, when the provider published one.</summary>
    public string? Summary { get; init; }

    /// <summary>The mod author's published display name, when the provider published one.</summary>
    public string? Author { get; init; }

    /// <summary>Total published downloads, when mod.io reported stats for the project.</summary>
    public long? Downloads { get; init; }

    /// <summary>The project description as plain text, when the provider published one.</summary>
    public string? Description { get; init; }

    /// <summary>The canonical HTTPS mod.io project page, when safely known.</summary>
    public string? ProjectUrl { get; init; }

    /// <summary>A profile-safe display name: separators, commas and characters a file stem rejects
    /// are folded to spaces, falling back to the mod.io name id.</summary>
    public string ProfileName => CleanName(Name, NameId);

    private static string CleanName(string name, string nameId)
    {
        var characters = name.Select(character =>
            char.IsControl(character) || character is '/' or '\\' or ',' or ':' or '*'
                or '?' or '"' or '<' or '>' or '|'
                ? ' '
                : character).ToArray();
        var cleaned = string.Join(' ', new string(characters)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (cleaned.Length > 80)
            cleaned = cleaned[..80].TrimEnd();
        return !string.IsNullOrWhiteSpace(cleaned)
            && PathSafety.TryFileStem(cleaned, 80, out _)
                ? cleaned
                : nameId;
    }
}

/// <summary>One public mod.io DRG catalogue result. Discovery metadata only; applying a
/// selection resolves the exact file again.</summary>
public sealed record DrgModIoHit(
    long ModId,
    string NameId,
    string Name,
    string? Summary,
    string? Version,
    long? FileId,
    long? Size)
{
    /// <summary>The provider-prefixed content selector.</summary>
    public string Key => "modio:" + NameId;

    /// <summary>The published approval category normalized from the mod's mod.io tags.</summary>
    public DrgModApproval Approval { get; init; }

    /// <summary>The mod author's published display name, when the provider published one.</summary>
    public string? Author { get; init; }

    /// <summary>Total published downloads, when mod.io reported stats for the project.</summary>
    public long? Downloads { get; init; }

    /// <summary>The canonical HTTPS mod.io project page, when safely known.</summary>
    public string? ProjectUrl { get; init; }
}

/// <summary>The resolved main file plus every dependency mod.io lists for it. The graph maps each
/// mod id to its direct dependencies, so nested chains stay visible after installation.</summary>
public sealed record DrgModIoResolution(
    DrgModIoFile Main,
    IReadOnlyList<DrgModIoFile> Dependencies,
    IReadOnlyDictionary<long, IReadOnlyList<long>> DependencyGraph,
    IReadOnlyList<string> Warnings)
{
    /// <summary>The direct dependencies of one resolved mod.</summary>
    public IReadOnlyList<long> DependenciesOf(long modId) =>
        DependencyGraph.TryGetValue(modId, out var direct) ? direct : [];
}

/// <summary>Resolves mod.io Deep Rock Galactic catalogue links through the public web API the
/// mod.io site itself uses. No account, token or API key is involved; the signed download URL is
/// valid for a short window and is fetched immediately.</summary>
internal sealed class DrgModIoClient(HttpClient http)
{
    private const string PublicApiRoot = "https://mod.io/v1/games/@drg/mods/";
    private const int MaxDependencyDepth = 8;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Searches the public DRG catalogue.</summary>
    public async Task<IReadOnlyList<DrgModIoHit>> SearchAsync(
        string query,
        int limit,
        int offset,
        CancellationToken ct)
    {
        var url = PublicApiRoot.TrimEnd('/')
            + "?_limit=" + Math.Clamp(limit, 1, 100).ToString(
                System.Globalization.CultureInfo.InvariantCulture)
            + "&_offset=" + Math.Max(0, offset).ToString(
                System.Globalization.CultureInfo.InvariantCulture)
            + "&_sort=-downloads_total";
        if (!string.IsNullOrWhiteSpace(query))
            url += "&_q=" + Uri.EscapeDataString(query.Trim());
        var found = await GetAsync<ListDto<ModDto>>(url, ct)
            .ConfigureAwait(false);
        return found.Data
            .Select(mod => new DrgModIoHit(
                mod.Id,
                mod.NameId,
                string.IsNullOrWhiteSpace(mod.Name) ? mod.NameId : mod.Name,
                string.IsNullOrWhiteSpace(mod.Summary) ? null : mod.Summary,
                string.IsNullOrWhiteSpace(mod.ModFile?.Version) ? null : mod.ModFile.Version,
                mod.ModFile?.Id,
                mod.ModFile?.Size)
            {
                Approval = ApprovalOf(mod),
                Author = AuthorOf(mod),
                Downloads = mod.Stats?.DownloadsTotal,
                ProjectUrl = ProjectUrlOf(mod, null),
            })
            .ToArray();
    }

    /// <summary>Resolves the link's file and, when the mod declares dependencies, every mod it
    /// needs, recursively. A dependency without a downloadable file is reported and skipped.</summary>
    public async Task<DrgModIoResolution> ResolveAsync(
        DrgModIoLink link,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        var mod = await GetAsync<ModDto>(
                PublicApiRoot + "@" + Uri.EscapeDataString(link.NameId), ct)
            .ConfigureAwait(false);
        var file = link.FileId is { } pinned
            ? await GetAsync<FileDto>(
                PublicApiRoot + mod.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "/files/" + pinned.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ct).ConfigureAwait(false)
            : mod.ModFile
                ?? throw new InvalidOperationException(
                    $"mod.io mod '{link.NameId}' has no published file.");
        var main = ToFile(mod, file, link.PageUrl);
        var dependencies = new List<DrgModIoFile>();
        var graph = new Dictionary<long, IReadOnlyList<long>>();
        var warnings = new List<string>();
        if (mod.Dependencies)
        {
            var seen = new HashSet<long> { mod.Id };
            var level = new List<ModDto> { mod };
            for (var depth = 0; depth < MaxDependencyDepth && level.Count > 0; depth++)
            {
                var next = new List<ModDto>();
                foreach (var entry in level)
                {
                    if (!entry.Dependencies)
                    {
                        graph.TryAdd(entry.Id, []);
                        continue;
                    }
                    var found = await GetAsync<ListDto<ModDto>>(
                        PublicApiRoot + entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + "/dependencies?_limit=100",
                        ct).ConfigureAwait(false);
                    graph[entry.Id] = found.Data.Select(dependency => dependency.Id).ToArray();
                    foreach (var dependency in found.Data)
                    {
                        if (!seen.Add(dependency.Id))
                            continue;
                        if (dependency.ModFile is not { } dependencyFile)
                        {
                            warnings.Add($"mod.io dependency '{dependency.Name}' has no published file; skipped.");
                            continue;
                        }
                        dependencies.Add(ToFile(dependency, dependencyFile, null));
                        next.Add(dependency);
                    }
                }
                level = next;
            }
        }
        graph.TryAdd(mod.Id, []);
        foreach (var dependency in dependencies)
            graph.TryAdd(dependency.ModId, []);
        return new DrgModIoResolution(main, dependencies, graph, warnings);
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken ct)
    {
        using var response = await SendAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(
                $"mod.io returned nothing for '{url}'. Check the link or use a pinned "
                + "#<mod id>/<file id> fragment.");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"HTTP {(int)response.StatusCode} {response.ReasonPhrase} from {url}.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var value = await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct)
            .ConfigureAwait(false);
        return value ?? throw new InvalidDataException($"mod.io returned an empty response for {url}.");
    }

    private async Task<HttpResponseMessage> SendAsync(
        string url,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.TryAddWithoutValidation("X-Modio-Key", "web");
            request.Headers.TryAddWithoutValidation("X-Modio-Origin", "web");
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Rook", "1.0"));
            var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (DrgHttpRetry.ShouldRetry(response, attempt))
            {
                var delay = DrgHttpRetry.Delay(response, attempt);
                response.Dispose();
                await Task.Delay(delay, ct).ConfigureAwait(false);
                continue;
            }
            return response;
        }
    }

    private static DrgModIoFile ToFile(ModDto mod, FileDto file, string? pageUrl)
    {
        if (string.IsNullOrWhiteSpace(file.Download?.BinaryUrl))
        {
            throw new InvalidOperationException(
                $"mod.io mod '{mod.Name}' has no downloadable file. It may be hidden or awaiting "
                + "mod.io approval.");
        }
        return new DrgModIoFile(
            mod.Id,
            mod.NameId,
            string.IsNullOrWhiteSpace(mod.Name) ? mod.NameId : mod.Name,
            file.Id,
            string.IsNullOrWhiteSpace(file.FileName) ? $"mod-{file.Id}.zip" : file.FileName,
            file.Size,
            file.Download.BinaryUrl,
            pageUrl ?? $"https://mod.io/g/drg/m/{mod.NameId}",
            string.IsNullOrWhiteSpace(file.Version) ? null : file.Version,
            string.IsNullOrWhiteSpace(file.FileHash?.Md5) ? null : file.FileHash.Md5)
        {
            Approval = ApprovalOf(mod),
            Summary = TextOrNull(mod.Summary),
            Author = AuthorOf(mod),
            Downloads = mod.Stats?.DownloadsTotal,
            Description = DescriptionOf(mod),
            ProjectUrl = ProjectUrlOf(mod, pageUrl),
        };
    }

    private static DrgModApproval ApprovalOf(ModDto mod) =>
        DrgModApprovalTags.FromTags(mod.Tags?.Select(tag => tag.Name));

    private static string? TextOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? AuthorOf(ModDto mod) =>
        TextOrNull(mod.SubmittedBy?.Username) ?? TextOrNull(mod.SubmittedBy?.Name);

    private static string? DescriptionOf(ModDto mod)
    {
        var plain = TextOrNull(mod.DescriptionPlaintext);
        if (plain is not null)
            return plain;
        var html = TextOrNull(mod.Description);
        if (html is null)
            return null;
        var stripped = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " "));
        var collapsed = string.Join(
            ' ',
            stripped.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length == 0 ? null : collapsed;
    }

    private static string? ProjectUrlOf(ModDto mod, string? fallback) =>
        DrgModIoLink.CanonicalProjectUrl(mod.ProfileUrl)
        ?? DrgModIoLink.CanonicalProjectUrl(fallback)
        ?? DrgModIoLink.CanonicalProjectUrl($"https://mod.io/g/drg/m/{mod.NameId}");

    private sealed class ModDto
    {
        [JsonPropertyName("id")] public long Id { get; init; }

        [JsonPropertyName("name")] public string Name { get; init; } = "";

        [JsonPropertyName("name_id")] public string NameId { get; init; } = "";

        [JsonPropertyName("summary")] public string? Summary { get; init; }

        [JsonPropertyName("dependencies")] public bool Dependencies { get; init; }

        [JsonPropertyName("modfile")] public FileDto? ModFile { get; init; }

        [JsonPropertyName("tags")] public List<TagDto>? Tags { get; init; }

        [JsonPropertyName("submitted_by")] public UserDto? SubmittedBy { get; init; }

        [JsonPropertyName("stats")] public StatsDto? Stats { get; init; }

        [JsonPropertyName("profile_url")] public string? ProfileUrl { get; init; }

        [JsonPropertyName("description")] public string? Description { get; init; }

        [JsonPropertyName("description_plaintext")] public string? DescriptionPlaintext { get; init; }
    }

    private sealed class TagDto
    {
        [JsonPropertyName("name")] public string? Name { get; init; }
    }

    private sealed class UserDto
    {
        [JsonPropertyName("username")] public string? Username { get; init; }

        [JsonPropertyName("name")] public string? Name { get; init; }
    }

    private sealed class StatsDto
    {
        [JsonPropertyName("downloads_total")] public long? DownloadsTotal { get; init; }
    }

    private sealed class FileDto
    {
        [JsonPropertyName("id")] public long Id { get; init; }

        [JsonPropertyName("filename")] public string FileName { get; init; } = "";

        [JsonPropertyName("filesize")] public long Size { get; init; }

        [JsonPropertyName("version")] public string? Version { get; init; }

        [JsonPropertyName("filehash")] public HashDto? FileHash { get; init; }

        [JsonPropertyName("download")] public DownloadDto? Download { get; init; }
    }

    private sealed class HashDto
    {
        [JsonPropertyName("md5")] public string? Md5 { get; init; }
    }

    private sealed class DownloadDto
    {
        [JsonPropertyName("binary_url")] public string? BinaryUrl { get; init; }
    }

    private sealed class ListDto<T>
    {
        [JsonPropertyName("data")] public List<T> Data { get; init; } = [];
    }
}
