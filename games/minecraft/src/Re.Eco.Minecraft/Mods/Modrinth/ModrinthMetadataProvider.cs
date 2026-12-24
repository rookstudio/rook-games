using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Re.Eco.Minecraft.Mods.Modrinth;

/// <summary>Reads Modrinth's version API into Eco's own governed <see cref="ModArtifact"/> surface:
/// exact byte size, published digests, a credential-free HTTPS download and provenance URL, and a
/// typed dependency list. Search is delegated to the neutral search seam; only the governed
/// download path is owned here, because a desired-state plan must not trust a discovery hit.
///
/// <para>This is deliberately independent of ReLib's package-level <c>ModVersionCandidate</c>: that
/// type is a cross-repo published boundary, and the exact-size + dependency-closure authority the
/// planner requires is Eco's own contract, mapped straight from the provider's raw response.</para></summary>
internal sealed class ModrinthMetadataProvider : IModMetadataProvider
{
    // Recognized Modrinth dependency relations. An unrecognized one is not silently dropped: it
    // makes the closure unprovable, so the planner refuses the artifact rather than resolve a
    // partial graph.
    private const string Required = "required";
    private const string Optional = "optional";
    private const string Incompatible = "incompatible";
    private const string Embedded = "embedded";

    private readonly IModSearchProvider _search;
    private readonly HttpClient _http;

    public ModrinthMetadataProvider(IModSearchProvider search, HttpClient http)
    {
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public string Provider => "modrinth";

    public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        _search.SearchAsync(query, minecraftVersion, loader, ct);

    public async Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
        string projectId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        // An absolute URL so this never depends on a shared HttpClient.BaseAddress another component
        // set. The whole path from here — deserialize into the DTOs below and map into ModArtifact —
        // is what the unit tests exercise through a canned transport, because a mock placed after
        // deserialization would leave the one part most likely to drift from Modrinth untested.
        var url = $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectId)}/version";
        var versions = await _http.GetFromJsonAsync<IReadOnlyList<ModrinthVersion>>(url, ct)
            .ConfigureAwait(false) ?? [];

        var artifacts = new List<ModArtifact>();
        foreach (var version in versions)
        {
            var artifact = Map(projectId, version);
            if (artifact is not null)
                artifacts.Add(artifact);
        }

        return artifacts;
    }

    private static ModArtifact? Map(string projectId, ModrinthVersion version)
    {
        // The primary file is the artifact; a version with none is not installable and is skipped
        // rather than turned into an unprovable pin.
        var primary = version.Files.FirstOrDefault(file => file.Primary)
            ?? version.Files.FirstOrDefault();
        if (primary is null || string.IsNullOrWhiteSpace(primary.Url))
            return null;
        if (!Uri.TryCreate(primary.Url, UriKind.Absolute, out var downloadUrl))
            return null;
        if (!Uri.TryCreate(
                $"https://api.modrinth.com/v2/version/{Uri.EscapeDataString(version.Id)}",
                UriKind.Absolute,
                out var provenanceUrl))
            return null;

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(primary.Hashes.Sha512))
            hashes["sha512"] = primary.Hashes.Sha512!.ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(primary.Hashes.Sha1))
            hashes["sha1"] = primary.Hashes.Sha1!.ToLowerInvariant();

        var dependencies = new List<ModDependency>();
        var closureKnown = true;
        foreach (var dependency in version.Dependencies ?? [])
        {
            var relation = dependency.DependencyType switch
            {
                Required => (ModRelation?)ModRelation.Required,
                Incompatible => ModRelation.Conflicts,
                Optional or Embedded => ModRelation.Optional,
                // An unknown relation cannot be reasoned about; the closure is no longer provable.
                _ => null,
            };
            if (relation is null)
            {
                closureKnown = false;
                continue;
            }

            // A required dependency with no project id points at a version we cannot resolve to a
            // root: the closure is unprovable and the planner must refuse this artifact.
            if (string.IsNullOrWhiteSpace(dependency.ProjectId))
            {
                if (relation == ModRelation.Required)
                    closureKnown = false;
                continue;
            }

            dependencies.Add(new ModDependency("modrinth", dependency.ProjectId, relation.Value));
        }

        return new ModArtifact(
            Provider: "modrinth",
            // The requested id is the key the planner matches on; the response's canonical id may be
            // a different spelling (slug vs id), so the pin keeps the id it was asked for.
            ProjectId: projectId,
            FileId: version.Id,
            Version: version.VersionNumber,
            DownloadUrl: downloadUrl,
            ProvenanceUrl: provenanceUrl,
            Hashes: hashes,
            ExactSize: primary.Size,
            FileName: primary.Filename,
            Compatibility: new ModCompatibility(version.GameVersions ?? [], version.Loaders ?? []),
            Dependencies: dependencies,
            // Recency is the "latest" signal: the planner picks the highest rank first.
            Rank: version.DatePublished.UtcTicks,
            DependencyClosureKnown: closureKnown)
        {
            DisplayName = string.IsNullOrWhiteSpace(version.Name) ? null : version.Name.Trim(),
            ProjectUrl = ModProjectUrls.Modrinth(projectId),
        };
    }
}

internal sealed record ModrinthVersion
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("version_number")]
    public string VersionNumber { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("game_versions")]
    public IReadOnlyList<string>? GameVersions { get; init; }

    [JsonPropertyName("loaders")]
    public IReadOnlyList<string>? Loaders { get; init; }

    [JsonPropertyName("date_published")]
    public DateTimeOffset DatePublished { get; init; }

    [JsonPropertyName("files")]
    public IReadOnlyList<ModrinthFile> Files { get; init; } = [];

    [JsonPropertyName("dependencies")]
    public IReadOnlyList<ModrinthDependency>? Dependencies { get; init; }
}

internal sealed record ModrinthFile
{
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("filename")]
    public string Filename { get; init; } = string.Empty;

    [JsonPropertyName("primary")]
    public bool Primary { get; init; }

    [JsonPropertyName("size")]
    public long Size { get; init; }

    [JsonPropertyName("hashes")]
    public ModrinthHashes Hashes { get; init; } = new();
}

internal sealed record ModrinthHashes
{
    [JsonPropertyName("sha1")]
    public string? Sha1 { get; init; }

    [JsonPropertyName("sha512")]
    public string? Sha512 { get; init; }
}

internal sealed record ModrinthDependency
{
    [JsonPropertyName("version_id")]
    public string? VersionId { get; init; }

    [JsonPropertyName("project_id")]
    public string? ProjectId { get; init; }

    [JsonPropertyName("dependency_type")]
    public string DependencyType { get; init; } = string.Empty;
}
