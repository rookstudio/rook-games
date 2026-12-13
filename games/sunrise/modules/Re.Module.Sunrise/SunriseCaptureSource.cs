using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's capture surface: each instance's <c>screenshots/</c> folder and its
/// <c>screenshots/debug/</c> subtree. The game writes PNG screenshots; the platform owns the
/// bounded index, thumbnails and sharing, and this adapter never reads image bytes.</summary>
internal sealed class SunriseCaptureSource(SunriseState state) : ICaptureSource
{
    private static readonly string[] ScreenshotExtensions = [".png"];

    /// <inheritdoc />
    public string GameId => SunriseGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        IReadOnlyList<SunriseLocalInstance> selected;
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            selected = instances;
        }
        else if (SunriseTargets.TryFind(instances, request.InstanceId, out var instance))
        {
            selected = [instance];
        }
        else
        {
            throw new CaptureException(
                CaptureErrorCodes.NoSource,
                $"Sunrise has no instance '{request.InstanceId}'.");
        }

        var roots = new List<CaptureRoot>(selected.Count * 2);
        foreach (var item in selected)
        {
            ct.ThrowIfCancellationRequested();
            var screenshots = Path.GetFullPath(Path.Combine(item.Home, "screenshots"));
            roots.Add(new CaptureRoot(
                "screenshots",
                item.Id,
                screenshots,
                ScreenshotExtensions,
                "Screenshots"));
            roots.Add(new CaptureRoot(
                "screenshots/debug",
                item.Id,
                Path.Combine(screenshots, "debug"),
                ScreenshotExtensions,
                "Debug screenshots",
                Recursive: true));
        }

        return roots;
    }
}
