using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Which screenshot layout a platform uses. It is explicit so the path rules are tested
/// on any host; only the chosen branch is used at run time.</summary>
internal enum HytaleCapturePlatform
{
    Windows,
    Linux,
    MacOS,
}

/// <summary>Hytale's capture sources. The client writes <c>Hytale Screenshots</c> beside the
/// client executable on Linux and into the user's Pictures folder on Windows; macOS has no
/// documented location, so it declares none. The Windows folder is user-wide and is declared as a
/// global root (<see cref="CaptureRoot.InstanceId"/> null) independent of any instance.</summary>
internal sealed class HytaleCaptureSource(
    HytaleGame game,
    string? picturesDirectory = null) : ICaptureSource
{
    /// <summary>The folder name the client writes, shared by every documented platform.</summary>
    internal const string FolderName = "Hytale Screenshots";

    /// <summary>The stable source id for the one screenshot folder.</summary>
    internal const string RootId = "screenshots";

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    /// <inheritdoc />
    public string GameId => HytaleGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var requested = string.IsNullOrWhiteSpace(request.InstanceId)
            ? null
            : request.InstanceId.Trim();
        return RootsFor(
            CurrentPlatform(),
            Pictures(picturesDirectory),
            document.Instances,
            requested);
    }

    /// <summary>Resolves the declared roots for one platform. Paths follow the published
    /// client documentation; a platform without evidence returns an explicit refusal.</summary>
    internal static IReadOnlyList<CaptureRoot> RootsFor(
        HytaleCapturePlatform platform,
        string picturesDirectory,
        IReadOnlyList<HytaleInstance> instances,
        string? requestedInstanceId,
        string? selectedInstanceId = null)
    {
        ArgumentNullException.ThrowIfNull(instances);
        _ = selectedInstanceId;
        var globalRequested = string.Equals(
            requestedInstanceId, CaptureInstanceIds.Global, StringComparison.OrdinalIgnoreCase);
        var concreteRequested = requestedInstanceId is not null && !globalRequested;
        HytaleInstance? only = null;
        if (concreteRequested)
        {
            only = instances.FirstOrDefault(instance => string.Equals(
                instance.Id, requestedInstanceId, StringComparison.Ordinal));
            if (only is null)
            {
                throw new CaptureException(
                    CaptureErrorCodes.NoSource,
                    $"No Hytale instance '{requestedInstanceId}' holds screenshots.");
            }
        }

        switch (platform)
        {
            case HytaleCapturePlatform.Windows:
                return
                [
                    new CaptureRoot(
                        RootId,
                        InstanceId: null,
                        Path.Combine(picturesDirectory, FolderName),
                        ImageExtensions,
                        FolderName),
                ];

            case HytaleCapturePlatform.Linux:
                if (globalRequested)
                    return [];
                return instances
                    .Where(instance => only is null
                        || string.Equals(instance.Id, only.Id, StringComparison.Ordinal))
                    .Select(instance => new CaptureRoot(
                        RootId,
                        instance.Id,
                        Path.Combine(instance.GameDirectory, "Client", FolderName),
                        ImageExtensions,
                        FolderName))
                    .ToArray();

            default:
                throw new CaptureException(
                    CaptureErrorCodes.NoSource,
                    "Hytale's macOS screenshot folder is not documented; no root is declared "
                    + "rather than guessing one.");
        }
    }

    private static HytaleCapturePlatform CurrentPlatform() =>
        OperatingSystem.IsWindows()
            ? HytaleCapturePlatform.Windows
            : OperatingSystem.IsMacOS()
                ? HytaleCapturePlatform.MacOS
                : HytaleCapturePlatform.Linux;

    private static string Pictures(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Path.GetFullPath(overridePath);
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrWhiteSpace(pictures))
        {
            pictures = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        }

        return Path.GetFullPath(pictures);
    }
}
