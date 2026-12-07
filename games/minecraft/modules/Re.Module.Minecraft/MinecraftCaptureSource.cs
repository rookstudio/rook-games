using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's capture capability: the instance's sealed <c>screenshots</c> subtree,
/// resolved through the same storage boundary a save and an install already agree on. The
/// platform owns the bounded index; this adapter only declares the root and the image suffixes the
/// game writes.</summary>
internal sealed class MinecraftCaptureSource(
    MinecraftPlugin minecraft,
    KernelWorkspace workspace) : ICaptureSource
{
    private static readonly string[] ScreenshotExtensions = [".png", ".jpg", ".jpeg"];

    public string GameId => MinecraftReadiness.EcosystemId;

    public async Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        var registry = new MinecraftInstanceRegistry(minecraft.ActiveStore);
        IReadOnlyList<MinecraftInstance> instances;
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            instances = await registry.ListAsync(ct).ConfigureAwait(false);
        }
        else
        {
            var instance = await registry.GetAsync(request.InstanceId, ct).ConfigureAwait(false)
                ?? throw new CaptureException(
                    CaptureErrorCodes.NoSource,
                    $"Minecraft has no instance '{request.InstanceId}'.");
            instances = [instance];
        }

        var roots = new List<CaptureRoot>(instances.Count);
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            var boundary = await minecraft.DescribeStorageAsync(
                    new Re.Abi.EntityRef(MinecraftPlugin.Kind, instance.Id), ct)
                .ConfigureAwait(false);
            var screenshots = boundary.SealedSubtrees.FirstOrDefault(subtree =>
                string.Equals(subtree.Kind, "fs", StringComparison.Ordinal)
                && (string.Equals(subtree.Prefix, "screenshots", StringComparison.Ordinal)
                    || subtree.Prefix.EndsWith(
                        "/screenshots", StringComparison.Ordinal)));
            if (screenshots is null)
                continue;

            roots.Add(new CaptureRoot(
                "screenshots",
                instance.Id,
                Path.GetFullPath(Path.Combine(
                    workspace.World,
                    screenshots.Prefix.Replace('/', Path.DirectorySeparatorChar))),
                ScreenshotExtensions,
                "Screenshots"));
        }

        return roots;
    }
}
