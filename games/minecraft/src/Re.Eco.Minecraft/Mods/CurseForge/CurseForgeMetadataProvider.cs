using Re.Eco.Minecraft.Packs.CurseForge;
using ReLib.Mods.Abstractions;
using ReLib.Mods.Providers.CurseForge;

namespace Re.Eco.Minecraft.Mods.CurseForge;

/// <summary>Projects CurseForge file metadata onto this ecosystem's governed
/// <see cref="ModArtifact"/> surface. The key-aware client owns endpoints, exact size, hashes,
/// loader facets and dependency edges; this adapter only maps the relation enumeration and refuses
/// a file that cannot become a governed download.</summary>
internal sealed class CurseForgeMetadataProvider : IModMetadataProvider
{
    private const int RequiredRelation = 3;
    private const int IncompatibleRelation = 5;
    private const string ProviderName = "curseforge";

    private readonly CurseForgeApiClient _api;

    public CurseForgeMetadataProvider(string? apiKey, HttpClient http)
    {
        _api = new CurseForgeApiClient(apiKey, http);
    }

    public string Provider => ProviderName;

    public async Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        IReadOnlyList<CurseForgeModHit> results;
        try
        {
            results = await _api.SearchAsync(
                query, limit: 20, offset: 0, minecraftVersion, loader, ct).ConfigureAwait(false);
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
                result.ProjectId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                result.Name,
                result.Description))
            .ToArray();
    }

    public async Task<IReadOnlyList<ModArtifact>> GetVersionsAsync(
        string projectId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (!int.TryParse(projectId, out var modId))
            throw new ModResolutionException(
                $"CurseForge project id '{projectId}' is not the numeric id the API addresses mods by.");

        IReadOnlyList<CurseForgeFileMetadata> files;
        try
        {
            files = await _api.GetFileMetadataListAsync(modId, ct).ConfigureAwait(false);
        }
        catch (CurseForgeApiClient.CurseForgeApiException exception)
        {
            throw new ModResolutionException(
                $"The CurseForge API could not read project {projectId}: {exception.Message}",
                exception);
        }

        var artifacts = new List<ModArtifact>(files.Count);
        foreach (var file in files)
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
                    dependency.ProjectId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    relation.Value));
            }

            artifacts.Add(new ModArtifact(
                Provider: ProviderName,
                ProjectId: projectId,
                FileId: file.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Version: file.DisplayName,
                DownloadUrl: downloadUrl,
                ProvenanceUrl: provenanceUrl,
                Hashes: file.Hashes,
                ExactSize: file.ExactSize,
                FileName: file.FileName,
                Compatibility: new ModCompatibility(file.GameVersions, file.Loaders),
                Dependencies: dependencies,
                Rank: file.PublishedAt.Ticks,
                DependencyClosureKnown: closureKnown));
        }

        return artifacts;
    }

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
