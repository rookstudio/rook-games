using Re.Product;

namespace Re.Eco.HoYo;

/// <summary>The read-only capture capability for one HoYo title. The descriptor owns the verified
/// screenshot folder from HYP <c>game_screenshot_dir</c>; the suffixes are the ones the install
/// actually contains, so the launcher never claims an image format the game did not write.</summary>
public sealed class HoYoCaptureSource(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery) : ICaptureSource
{
    private const int MaximumScannedFiles = 512;

    private static readonly string[] ImageSuffixes =
        [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    /// <inheritdoc />
    public string GameId => game.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.IsNullOrWhiteSpace(request.InstanceId)
            && !string.Equals(
                request.InstanceId, game.InstanceId, StringComparison.OrdinalIgnoreCase))
        {
            throw new CaptureException(
                CaptureErrorCodes.NoSource,
                $"{game.DisplayName} has no instance '{request.InstanceId}'; it publishes the "
                + $"single install instance '{game.InstanceId}'.");
        }

        ct.ThrowIfCancellationRequested();
        if (game.ScreenshotDirectoryName is not { Length: > 0 } relative)
            return [];

        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        if (result.Install is not { Located: true } install)
            return [];

        var directory = Path.Combine(install.Root!, relative);
        if (!Directory.Exists(directory))
            return [];

        var extensions = ObservedImageSuffixes(directory);
        if (extensions.Count == 0)
            return [];

        return
        [
            new CaptureRoot(
                "screenshots",
                game.InstanceId,
                Path.GetFullPath(directory),
                extensions,
                "Screenshots"),
        ];
    }

    private static IReadOnlyList<string> ObservedImageSuffixes(string directory)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var scanned = 0;
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (++scanned > MaximumScannedFiles)
                    break;
                var suffix = Path.GetExtension(file).ToLowerInvariant();
                if (ImageSuffixes.Contains(suffix, StringComparer.Ordinal))
                    seen.Add(suffix);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return seen.OrderBy(suffix => suffix, StringComparer.Ordinal).ToArray();
    }
}
