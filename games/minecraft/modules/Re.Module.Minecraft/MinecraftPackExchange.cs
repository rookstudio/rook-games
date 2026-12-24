using System.Net.Http;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Pack catalogue discovery and create-from-provider for the private editor exchange. Only
/// the two built-in catalogues are reachable through their already-configured browser; a client
/// supplies a provider token and a catalogue project id, never a URL or local path.</summary>
internal sealed class MinecraftPackExchange(
    ModrinthPackBrowser? browser,
    CurseForgePackBrowser? curseForgeBrowser,
    Func<PackOperationsAdapter>? adapter = null)
{
    internal const string ModrinthId = "modrinth";
    internal const string CurseForgeId = "curseforge";

    private const int SearchLimit = 20;
    private const string ModrinthUnavailable =
        "Modrinth modpack discovery is not available in this build.";
    private const string CurseForgeUnavailable =
        "CurseForge modpacks need a configured CurseForge API key (RELIB_CURSEFORGE_API_KEY).";

    public PackSource[] Sources() =>
    [
        new(ModrinthId, "Modrinth", browser is null ? ModrinthUnavailable : null),
        new(CurseForgeId, "CurseForge", curseForgeBrowser is null ? CurseForgeUnavailable : null),
    ];

    public async Task<PackHit[]> SearchAsync(PackQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var provider = Provider(query.Provider);
        if (provider == CurseForgeId && curseForgeBrowser is null)
            throw Refusal(CurseForgeUnavailable);
        if (provider == ModrinthId && browser is null)
            throw Refusal(ModrinthUnavailable);
        var text = (query.Query ?? string.Empty).Trim();
        var gameVersion = Optional(query.GameVersion);

        IReadOnlyList<ModpackSearchHit> hits;
        try
        {
            hits = provider == CurseForgeId
                ? await curseForgeBrowser!.SearchAsync(
                    text, SearchLimit, gameVersion, loader: null, ct).ConfigureAwait(false)
                : await browser!.SearchAsync(
                    text, SearchLimit, gameVersion, loader: null, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PackResolutionException exception)
        {
            throw Refusal(exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw Refusal("The modpack catalogue did not answer in time.");
        }
        catch (HttpRequestException)
        {
            throw Refusal("The modpack catalogue could not be reached.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Refusal("The modpack catalogue could not be read.");
        }

        return hits.Select(hit => new PackHit(
            hit.ProjectId,
            hit.Title,
            hit.Summary ?? string.Empty,
            hit.Downloads)).ToArray();
    }

    public async Task<string> AddAsync(PackCreate create, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var provider = Provider(create.Provider);
        if (provider == CurseForgeId && curseForgeBrowser is null)
            throw Refusal(CurseForgeUnavailable);
        if (provider == ModrinthId && browser is null)
            throw Refusal(ModrinthUnavailable);
        if (adapter is null)
            throw Refusal("Adding an instance from a modpack is not available in this build.");

        var name = (create.Name ?? string.Empty).Trim();
        if (name.Length == 0)
            throw Refusal("Enter a name for the new instance.");
        try
        {
            MinecraftInstanceRules.DisplayName(name, nameof(create.Name));
            _ = MinecraftInstanceRules.CreateId(name, nameof(create.Name));
        }
        catch (ArgumentException exception)
        {
            throw Refusal(exception.Message);
        }

        var project = (create.Project ?? string.Empty).Trim();
        var version = Optional(create.Version);
        var gameVersion = Optional(create.GameVersion);
        if (gameVersion is not null)
        {
            try
            {
                _ = MinecraftInstanceRules.MetadataId(gameVersion, nameof(create.GameVersion));
            }
            catch (ArgumentException exception)
            {
                throw Refusal(exception.Message);
            }
        }
        if (provider == CurseForgeId)
        {
            if (!int.TryParse(project, out var projectId) || projectId <= 0)
                throw Refusal("Choose a CurseForge modpack by its numeric project id.");
            if (version is not null && (!int.TryParse(version, out var fileId) || fileId <= 0))
                throw Refusal("The CurseForge version must be a numeric file id.");
        }
        else
        {
            if (!IsSafeModrinthProject(project))
                throw Refusal("Choose a Modrinth modpack by its project id or slug.");
            if (version is not null)
            {
                try
                {
                    _ = MinecraftInstanceRules.MetadataId(version, nameof(create.Version));
                }
                catch (ArgumentException exception)
                {
                    throw Refusal(exception.Message);
                }
            }
        }

        string? instanceId;
        ProductCommandResult result;
        try
        {
            var operations = adapter();
            (instanceId, result) = await operations.InstallNewInstanceAsync(
                new PackInstallInput(
                    project,
                    version,
                    gameVersion,
                    Loader: null,
                    Provider: provider == CurseForgeId
                        ? PackProvider.CurseForge
                        : PackProvider.Modrinth,
                    Instance: name,
                    AllowSources: "all",
                    Replace: false,
                    // The instance is brand new and its storage root was proven absent, so publisher
                    // overrides under config/ or saves/ cannot overwrite any user data.
                    AllowUserData: true,
                    Background: false),
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (PackCompatibilityException exception)
        {
            throw Refusal(exception.Message);
        }
        catch (PackResolutionException exception)
        {
            throw Refusal(exception.Message);
        }
        catch (OperationCanceledException)
        {
            throw Refusal("The modpack install did not finish in time.");
        }
        catch (HttpRequestException)
        {
            throw Refusal("The modpack could not be downloaded.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw Refusal(exception.Message is { Length: > 0 }
                ? exception.Message
                : "The modpack could not be installed.");
        }

        if (!result.Succeeded || string.IsNullOrEmpty(instanceId))
            throw Refusal(result.Error?.Message ?? "The modpack could not be installed.");
        return instanceId;
    }

    private static string Provider(string? value) =>
        (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            ModrinthId => ModrinthId,
            CurseForgeId => CurseForgeId,
            _ => throw Refusal("Choose Modrinth or CurseForge as the modpack source."),
        };

    private static string? Optional(string? value)
    {
        var trimmed = (value ?? string.Empty).Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static bool IsSafeModrinthProject(string project) =>
        project.Length is > 0 and <= 128
        && project is not ("." or "..")
        && !project.Contains("..", StringComparison.Ordinal)
        && project.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static SurfaceEditException Refusal(string message) =>
        new(SurfaceErrorCodes.SurfaceEditRejected, message);
}
