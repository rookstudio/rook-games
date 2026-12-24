using System.Globalization;
using Re.Eco.Minecraft.Packs.CurseForge;

namespace Re.Eco.Minecraft.Mods.CurseForge;

/// <summary>Projects CurseForge catalogue and file metadata onto this ecosystem's governed
/// <see cref="ModArtifact"/> surface. The key-aware client owns endpoints, exact size, hashes,
/// loader facets and dependency edges; this adapter only maps the relation enumeration and refuses
/// a file that cannot become a governed download. Project details already present in the API
/// responses enrich search and installed content facts without an extra request.</summary>
internal sealed class CurseForgeMetadataProvider : IModMetadataProvider
{
    private const int RequiredRelation = 3;
    private const int IncompatibleRelation = 5;
    private const string ProviderName = ModSearchSources.CurseForge;

    private readonly CurseForgeApiClient _client;

    public CurseForgeMetadataProvider(string? apiKey, HttpClient http)
    {
        _client = new CurseForgeApiClient(apiKey, http);
    }

    public string Provider => ProviderName;

    public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        SearchAsync(query, minecraftVersion, loader, 20, 0, ct);

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        int limit,
        int offset,
        CancellationToken ct = default)
    {
        IReadOnlyList<CurseForgeModHit> results;
        try
        {
            results = await _client.SearchAsync(
                query ?? string.Empty, limit, offset, minecraftVersion, loader, ct)
                .ConfigureAwait(false);
        }
        catch (CurseForgeApiClient.CurseForgeApiException exception)
        {
            throw new ModResolutionException(
                $"The CurseForge API could not search mods: {exception.Message}",
                exception);
        }

        return results
            .Select(result => new ModSearchHit(
                ProviderName,
                result.ProjectId.ToString(CultureInfo.InvariantCulture),
                result.Name ?? result.Slug ?? result.ProjectId.ToString(CultureInfo.InvariantCulture),
                result.Summary ?? string.Empty)
            {
                Author = Clean(result.Author),
                Downloads = result.Downloads,
                ProjectUrl = ModProjectUrls
                    .CurseForge(result.WebsiteUrl, result.Slug, result.ClassId)
                    ?.AbsoluteUri,
            })
            .ToArray();
    }

    public async Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
        string projectId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (!int.TryParse(projectId, out var modId))
            throw new ModResolutionException(
                $"CurseForge project id '{projectId}' is not the numeric id the API addresses mods by.");

        CurseForgeProjectFiles data;
        try
        {
            data = await _client.GetFilesAsync(modId, ct).ConfigureAwait(false);
        }
        catch (CurseForgeApiClient.CurseForgeApiException exception)
        {
            throw new ModResolutionException(
                $"The CurseForge API could not read project {projectId}: {exception.Message}",
                exception);
        }

        var project = data.Project;
        var projectUrl = ModProjectUrls.CurseForge(
            project?.WebsiteUrl, project?.Slug, project?.ClassId);
        var artifacts = new List<ModArtifact>(data.Files.Count);
        foreach (var file in data.Files)
        {
            // No governed download URL means the author opted this file out of third-party
            // distribution; it cannot become a promise and is skipped rather than trusted.
            if (!TryHttps(file.DownloadUrl, out var downloadUrl))
                continue;
            if (!TryHttps(file.ProvenanceUrl, out var provenanceUrl))
                continue;

            var dependencies = new List<ModDependency>();
            var closureKnown = true;
            foreach (var dependency in file.Dependencies)
            {
                var relation = dependency.RelationType switch
                {
                    RequiredRelation => (ModRelation?)ModRelation.Required,
                    IncompatibleRelation => ModRelation.Conflicts,
                    // Embedded library, optional dependency, tool, include — none block a closure.
                    1 or 2 or 4 or 6 => ModRelation.Optional,
                    _ => null,
                };
                if (relation is null)
                {
                    closureKnown = false;
                    continue;
                }
                if (dependency.ProjectId <= 0)
                {
                    if (relation == ModRelation.Required)
                        closureKnown = false;
                    continue;
                }
                dependencies.Add(new ModDependency(
                    ProviderName,
                    dependency.ProjectId.ToString(CultureInfo.InvariantCulture),
                    relation.Value));
            }

            artifacts.Add(new ModArtifact(
                Provider: ProviderName,
                ProjectId: projectId,
                FileId: file.FileId.ToString(CultureInfo.InvariantCulture),
                Version: file.DisplayName,
                DownloadUrl: downloadUrl,
                ProvenanceUrl: provenanceUrl,
                Hashes: file.Hashes,
                ExactSize: file.ExactSize,
                FileName: file.FileName,
                Compatibility: new ModCompatibility(file.GameVersions, file.Loaders),
                Dependencies: dependencies,
                Rank: file.PublishedAt.Ticks,
                DependencyClosureKnown: closureKnown)
            {
                Title = Clean(project?.Name),
                DisplayName = Clean(file.DisplayName),
                Author = Clean(project?.Author),
                Downloads = project?.Downloads,
                Description = Clean(project?.Summary),
                ProjectUrl = projectUrl,
            });
        }

        return artifacts;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryHttps(string? value, out Uri url)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) &&
            parsed.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(parsed.UserInfo))
        {
            url = parsed;
            return true;
        }

        url = null!;
        return false;
    }
}
