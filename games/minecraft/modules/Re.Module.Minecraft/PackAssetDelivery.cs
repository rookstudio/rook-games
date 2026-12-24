using Re.Eco.Minecraft.Content;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;

namespace Re.Module.Minecraft;

/// <summary>Seed optional game assets only when a pack is applied. The kernel owns the
/// verified downloads, while the player owns every live resource and shader pack.</summary>
internal static class PackAssetDelivery
{
    internal static async Task SeedAsync(
        KernelWorkspace workspace, string storageRoot, PackGenerationRecipe recipe, CancellationToken ct)
    {
        string? root = null;
        foreach (var download in recipe.Downloads)
        {
            if (PackGenerationSteps.AssetKind(download.Target) is not { } kind)
                continue;
            ct.ThrowIfCancellationRequested();
            root ??= PathSafety.CombineWithin(workspace.World, storageRoot);
            var source = PathSafety.CombineWithin(root,
                PackGenerationSteps.AssetSource(recipe.Generation, download.Target));
            var target = PathSafety.CombineWithin(root, download.Target);
            if (InstanceFileEditor.TraversesLink(workspace.World, source)
                || InstanceFileEditor.TraversesLink(workspace.World, target))
                throw new IOException($"Cannot install '{download.Target}' through a linked folder.");
            if (File.Exists(target) || Directory.Exists(target))
                continue;
            await MinecraftContentPacks.AddAsync(root, kind, source, ct: ct).ConfigureAwait(false);
        }
    }
}
