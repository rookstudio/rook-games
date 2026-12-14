using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria's capture capability. Camera Mode writes PNG snapshots to
/// <c>Captures</c> beside the tModLoader save, because the game derives the folder from
/// <c>Main.SavePath</c> and tModLoader makes that <c>Terraria/tModLoader</c>. An unpacked snapshot
/// is a folder of PNG chunks, so the root is recursive. The folder lives under the branch-specific
/// save root, not a user-wide Steam screenshots directory, so it stays bound to the single install
/// instance rather than a global root. The platform owns the bounded index; this adapter never reads
/// image bytes.</summary>
internal sealed class TerrariaCaptureSource(TerrariaGame game) : ICaptureSource
{
    private static readonly string[] CaptureExtensions = [".png"];

    /// <inheritdoc />
    public string GameId => TerrariaGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(request.InstanceId)
            && !string.Equals(
                request.InstanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            throw new CaptureException(
                CaptureErrorCodes.NoSource,
                $"Terraria has no instance '{request.InstanceId}'; its one install is "
                + $"'{ContentInstanceIds.Single}'.");
        }

        IReadOnlyList<CaptureRoot> roots =
        [
            new CaptureRoot(
                "captures",
                ContentInstanceIds.Single,
                Path.GetFullPath(Path.Combine(game.Layout.TModLoaderRoot, "Captures")),
                CaptureExtensions,
                "Camera Mode captures",
                Recursive: true),
        ];
        return Task.FromResult(roots);
    }
}
