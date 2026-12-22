using ReLib.Mods.Abstractions.Models;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Modrinth <c>.mrpack</c> inspection. ReLib owns the format, the archive guards and the
/// digest computation; this class keeps only the names the platform's planner and exporter speak.</summary>
internal static class MrpackArchive
{
    internal const string MinecraftUid = "net.minecraft";

    public static Task<InspectedPack> InspectAsync(string path, CancellationToken ct = default)
        => PackInspectionAdapter.InspectAsync(path, ImportPackFormat.MrPack, "mrpack", ct);

    public static Task<InspectedPack> InspectAsync(
        Stream stream,
        string? scratchDirectory = null,
        CancellationToken ct = default)
        => PackInspectionAdapter.InspectAsync(
            stream, ImportPackFormat.MrPack, "mrpack", scratchDirectory, ct);

    /// <summary>The dependency key a component uid is published under in an mrpack, or null when the
    /// format has no key for it. Export names exactly the keys an import resolves.</summary>
    internal static string? DependencyKey(string uid)
    {
        if (string.Equals(uid, MinecraftUid, StringComparison.Ordinal))
            return "minecraft";
        return uid switch
        {
            "net.fabricmc.fabric-loader" => "fabric-loader",
            "org.quiltmc.quilt-loader" => "quilt-loader",
            "net.minecraftforge" => "forge",
            "net.neoforged" => "neoforge",
            _ => null,
        };
    }
}
