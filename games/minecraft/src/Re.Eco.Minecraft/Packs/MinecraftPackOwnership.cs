namespace Re.Eco.Minecraft.Packs;

/// <summary>The one decision about which publisher-owned pack overrides the game-neutral deployment
/// engine may own. A target is excluded while another writer still owns it: the mod tree projection
/// and pack downloads write <c>mods/</c>, the direct resource-pack surface writes
/// <c>shaderpacks/</c> and <c>options.txt</c>, and user-custody subtrees are sealed. The same
/// predicate filters <see cref="PackOverrideStoreSteps"/> and the adapter, so no target has two
/// owners during the migration.
/// </summary>
internal static class MinecraftPackOwnership
{
    private static readonly string[] EngineTargets =
    [
        "defaultconfigs/",
        "kubejs/",
        "scripts/",
    ];

    private static readonly string[] OtherWriters =
    [
        "mods/",
        "mod-generations/",
        "saves/",
        "config/",
        "screenshots/",
        "resourcepacks/",
        "shaderpacks/",
        "logs/",
        "crash-reports/",
        "libraries/",
        "assets/",
        "versions/",
        "runtime/",
        "options.txt",
        "servers.dat",
        "usercache.json",
        "launcher_profiles.json",
    ];

    internal static bool IsEngineDeploymentTarget(string target)
    {
        var path = target.Replace('\\', '/').TrimStart('/');
        if (path.Length == 0
            || path.Split('/').Any(segment => segment is "." or ".." or ""))
        {
            return false;
        }
        if (!EngineTargets.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)))
            return false;
        return !OtherWriters.Any(prefix =>
            string.Equals(path, prefix, StringComparison.Ordinal)
            || path.StartsWith(prefix + "/", StringComparison.Ordinal));
    }
}
