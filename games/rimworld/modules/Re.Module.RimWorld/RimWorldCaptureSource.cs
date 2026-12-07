using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's capture capability. The game has no launcher-managed instance and keeps
/// screenshots beside its saves under the resolved configuration root; the platform owns the
/// bounded index and never guesses a second location.</summary>
internal sealed class RimWorldCaptureSource(RimWorldWorkspace workspace) : ICaptureSource
{
    private static readonly string[] ScreenshotExtensions = [".png", ".jpg", ".jpeg"];

    public string GameId => RimWorldGameStatus.EcosystemId;

    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(request.InstanceId)
            && !string.Equals(request.InstanceId, "local", StringComparison.OrdinalIgnoreCase))
        {
            throw new CaptureException(
                CaptureErrorCodes.NoSource,
                $"RimWorld has no instance '{request.InstanceId}'; its local save set is 'local'.");
        }

        ct.ThrowIfCancellationRequested();
        var install = workspace.ResolveInstall();
        IReadOnlyList<CaptureRoot> roots =
        [
            new CaptureRoot(
                "screenshots",
                "local",
                Path.Combine(install.ConfigDir, "Screenshots"),
                ScreenshotExtensions,
                "Screenshots"),
        ];
        return Task.FromResult(roots);
    }
}
