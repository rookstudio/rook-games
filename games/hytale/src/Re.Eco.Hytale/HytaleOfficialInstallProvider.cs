using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Discovers the official Hytale launcher's native data root, plus an explicit root that
/// points at one. The layout is `install/&lt;branch&gt;/package/game`.</summary>
internal sealed class HytaleOfficialInstallProvider : IExternalInstallProvider
{
    public string Id => "hytale-official";

    public string DisplayName => "Hytale official launcher";

    public ExternalInstallProviderResult Discover(
        ExternalInstallContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var candidates = new List<ExternalInstallCandidate>();
        var searched = new List<string>();

        if (context.Root is { } explicitRoot
            && !HytaleDiscoverySupport.LooksLikeGameDirectory(explicitRoot))
        {
            searched.Add(explicitRoot);
            candidates.AddRange(HytaleDiscoverySupport.OfficialCandidates(
                Id, DisplayName, explicitRoot, "official", "Hytale launcher"));
        }

        var dataRoot = Path.Combine(context.DataHome, "Hytale");
        searched.Add(dataRoot);
        candidates.AddRange(HytaleDiscoverySupport.OfficialCandidates(
            Id, DisplayName, dataRoot, "official", "Official launcher"));

        return new ExternalInstallProviderResult(candidates, searched);
    }
}
