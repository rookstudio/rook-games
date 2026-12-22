namespace Re.Eco.Minecraft.Packs;

/// <summary>Scratch directory for the rare path-based pack inspector entry points that receive a
/// stream. Production module code supplies the module cache root; the fallback keeps a test bin
/// directory self-contained instead of writing to an ambient system temp location.</summary>
internal static class PackScratch
{
    public static string Ensure(string? scratchDirectory)
    {
        var root = string.IsNullOrWhiteSpace(scratchDirectory)
            ? Path.Combine(AppContext.BaseDirectory, ".rook-minecraft-scratch")
            : Path.GetFullPath(scratchDirectory);
        Directory.CreateDirectory(root);
        return root;
    }
}
