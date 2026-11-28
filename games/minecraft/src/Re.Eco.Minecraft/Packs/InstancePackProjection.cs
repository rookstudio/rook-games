using ReLib.Meta.Abstractions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;

namespace Re.Eco.Minecraft.Packs;

/// <summary>Projects a self-built instance — one created and moulded with <c>mod add</c> rather than
/// imported from an archive — into the same <see cref="PackGenerationRecipe"/>/<see
/// cref="PackProvenance"/> pair an import records, so <c>pack export</c> can write it out. The
/// instance's game and loader become the pack's component roots; its active mod generation becomes
/// the pack's downloads, retargeted from the immutable generation staging path back to the plain
/// <c>mods/</c> path a pack names its files by, so a re-import lands them where the game loads them.
/// User config overrides are not synthesized: their bytes live only in the live world, so a first
/// export carries the mod set and the pinned versions, never a silent partial of the config tree.</summary>
internal static class InstancePackProjection
{
    private const string CurseForgeProvider = "curseforge";

    /// <summary>The plain in-instance directory a pack names its mod files under; the loaders all
    /// load from here, and it is what an import writes a download's target to.</summary>
    private const string ModsRoot = "mods/";

    /// <summary>Builds the recipe an export writes from <paramref name="instance"/> and its active
    /// mod generation (<paramref name="modGeneration"/>, null or empty for a vanilla instance with
    /// no mods). The recipe carries no overrides.</summary>
    public static PackGenerationRecipe Project(
        MinecraftInstance instance, ModGenerationRecipe? modGeneration)
    {
        var roots = new List<PackComponentRoot>
        {
            new(WellKnownUids.Minecraft, instance.GameVersion),
        };
        if (instance.Loader is { } loader)
            roots.Add(new PackComponentRoot(loader.Uid, loader.Version));

        var downloads = (modGeneration?.Items ?? [])
            .Select(Download)
            .OrderBy(download => download.Target, StringComparer.Ordinal)
            .ToArray();

        var generation = string.IsNullOrEmpty(modGeneration?.Generation)
            ? $"instance:{instance.Id}"
            : modGeneration.Generation;
        return new PackGenerationRecipe(generation, roots, downloads, []);
    }

    /// <summary>Synthesizes provenance for a pack the launcher is publishing for the first time: the
    /// instance names it, the version is a first release, and the digest is empty because no archive
    /// was read to fix one.</summary>
    public static PackProvenance Provenance(MinecraftInstance instance) =>
        new("mrpack", instance.Id, "1.0.0", Digest: string.Empty, instance.DisplayName);

    private static PlannedPackDownload Download(ModGenerationItem item)
    {
        var curseForge = string.Equals(item.Provider, CurseForgeProvider, StringComparison.OrdinalIgnoreCase);
        return new PlannedPackDownload(
            ModsRoot + Path.GetFileName(item.Target),
            [item.DownloadUrl],
            item.Promise,
            item.ExactSize,
            curseForge ? item.ProjectId : null,
            curseForge ? item.FileId : null);
    }
}
