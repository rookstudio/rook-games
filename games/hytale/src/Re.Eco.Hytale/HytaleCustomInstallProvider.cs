using Re.GameKit.Installs;

namespace Re.Eco.Hytale;

/// <summary>Discovers one explicit Hytale game directory or explicit root that already is a game
/// directory. It is the only provider that honors an override the user named directly.</summary>
internal sealed class HytaleCustomInstallProvider : IExternalInstallProvider
{
    public string Id => "hytale-custom";

    public string DisplayName => "Explicit Hytale tree";

    public ExternalInstallProviderResult Discover(
        ExternalInstallContext context,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        var candidates = new List<ExternalInstallCandidate>();
        var searched = new List<string>();
        if (context.GameDirectory is { } gameDirectory)
        {
            searched.Add(gameDirectory);
            Add(candidates, context, gameDirectory);
        }

        if (context.Root is { } root
            && HytaleDiscoverySupport.LooksLikeGameDirectory(root))
        {
            searched.Add(root);
            Add(candidates, context, root);
        }

        return new ExternalInstallProviderResult(candidates, searched);
    }

    private void Add(
        List<ExternalInstallCandidate> candidates,
        ExternalInstallContext context,
        string gameDirectory)
    {
        var directory = Path.GetFullPath(gameDirectory);
        var (root, branch, build) = HytaleDiscoverySupport.InferLayout(directory);
        var instanceLayout = HytaleDiscoverySupport.HasSegment(directory, "Instances");
        var userData = context.UserDataDirectory
            ?? (instanceLayout
                ? Path.Combine(directory, "UserData")
                : root is null
                    ? null
                    : Path.Combine(root, "UserData"));
        var java = context.RuntimeExecutable
            ?? (root is null
                ? null
                : instanceLayout
                    ? HytaleDiscoverySupport.FirstJava(
                        Path.Combine(root, "Jre"), Path.Combine(root, "jre"))
                    : HytaleDiscoverySupport.JavaForBranch(root, branch));
        var label = root is null ? "Custom Hytale tree" : "Hytale tree";
        var displayName = Path.GetFileName(directory) is { Length: > 0 } name
            ? name
            : "Hytale";
        candidates.Add(HytaleDiscoverySupport.Candidate(
            Id,
            DisplayName,
            "custom",
            label,
            displayName,
            root ?? string.Empty,
            directory,
            userData,
            java,
            branch,
            build,
            null,
            $"Explicit game directory; {branch}; {build ?? "unknown build"}"));
    }
}
