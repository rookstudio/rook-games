using ReLib.Mods.Abstractions;
using ReLib.Mods.Providers.CurseForge;

namespace Re.Eco.Minecraft.Packs.CurseForge;

/// <summary>Resolves a CurseForge pack file through ReLib's canonical API client. The provider
/// already owns the endpoints, keyed transport, project class id, hashes and distribution policy;
/// this adapter only turns its result into the pack inspector's exact contract and keeps the
/// platform's typed refusal. A file whose author withheld the artifact returns null, which the
/// inspector reports as an opted-out file.</summary>
internal sealed class CurseForgePackResolver : ICurseForgePackResolver
{
    private readonly CurseForgeModProvider _provider;

    public CurseForgePackResolver(string apiKey, HttpClient http)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        _provider = new CurseForgeModProvider(apiKey, http);
    }

    public async Task<CurseForgePackFile?> ResolveAsync(
        int projectId, int fileId, CancellationToken ct)
    {
        CurseForgeFileMetadata? file;
        try
        {
            file = await _provider.GetFileMetadataAsync(projectId, fileId, ct).ConfigureAwait(false);
        }
        catch (ModProviderException exception)
        {
            throw new PackResolutionException(
                $"The CurseForge API could not resolve file {fileId} of project {projectId}: "
                + exception.Message,
                exception);
        }

        if (file is null)
            throw new PackResolutionException(
                $"CurseForge file {fileId} of project {projectId} was not found.");
        if (string.IsNullOrWhiteSpace(file.FileName))
            throw new PackResolutionException(
                $"CurseForge file {fileId} publishes no file name to install under.");
        if (!TryHttps(file.DownloadUrl, out var url))
            return null;

        return new CurseForgePackFile(
            file.FileName, url, file.Hashes, file.ExactSize, file.ClassId);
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
