using ReLib.Mods.Abstractions.Models;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Prism/MultiMC instance inspection. ReLib owns the component list, the game-directory
/// discovery and the bounded override digests; this class only names the format for the platform.</summary>
internal static class PrismInstanceArchive
{
    internal const string ComponentIndex = "mmc-pack.json";
    internal const string InstanceConfig = "instance.cfg";

    public static Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
        => PackInspectionAdapter.InspectAsync(path, ImportPackFormat.MultiMc, "prism", ct);

    public static Task<InspectedPack> InspectAsync(
        Stream stream,
        string? scratchDirectory = null,
        CancellationToken ct = default)
        => PackInspectionAdapter.InspectAsync(
            stream, ImportPackFormat.MultiMc, "prism", scratchDirectory, ct);
}
