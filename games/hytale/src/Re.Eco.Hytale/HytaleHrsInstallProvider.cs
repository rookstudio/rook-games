using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Discovers hrs-launcher roots, where branches sit directly under the root rather than
/// under an official `install` folder.</summary>
internal sealed class HytaleHrsInstallProvider : IExternalInstallProvider
{
    public string Id => "hytale-hrs";

    public string DisplayName => "hrs-launcher";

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
            Scan(explicitRoot, candidates, searched);
        }

        Scan(Path.Combine(context.DataHome, "hrs-launcher"), candidates, searched);
        if (OperatingSystem.IsWindows() && context.LocalAppData is { } local)
            Scan(Path.Combine(local, "hrs-launcher"), candidates, searched);

        return new ExternalInstallProviderResult(candidates, searched);
    }

    private void Scan(
        string root,
        List<ExternalInstallCandidate> candidates,
        List<string> searched)
    {
        searched.Add(root);
        candidates.AddRange(HytaleDiscoverySupport.HrsCandidates(Id, DisplayName, root));
    }
}
