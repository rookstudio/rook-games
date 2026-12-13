using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's save capability: the instance's sealed user-owned subtrees, expressed as
/// absolute host paths and stable root ids. The platform engine owns capture and restore; this
/// adapter only resolves the same boundary a launch and a plan already agree on, so the three
/// never disagree about what is a person's own data.</summary>
internal sealed class MinecraftSaveGame(
    MinecraftPlugin minecraft,
    KernelWorkspace workspace) : ISaveGame
{
    public string GameId => MinecraftReadiness.EcosystemId;

    public async Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default)
    {
        var instances = await new MinecraftInstanceRegistry(minecraft.ActiveStore)
            .ListAsync(ct)
            .ConfigureAwait(false);
        var sets = new List<SaveSet>(instances.Count);
        foreach (var instance in instances)
        {
            ct.ThrowIfCancellationRequested();
            sets.Add(await DescribeAsync(instance, ct).ConfigureAwait(false));
        }

        return sets;
    }

    public async Task<SaveSet?> GetAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var instance = await new MinecraftInstanceRegistry(minecraft.ActiveStore)
            .GetAsync(instanceId, ct)
            .ConfigureAwait(false);
        return instance is null ? null : await DescribeAsync(instance, ct).ConfigureAwait(false);
    }

    private async Task<SaveSet> DescribeAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var boundary = await minecraft.DescribeStorageAsync(
                new EntityRef(MinecraftPlugin.Kind, instance.Id), ct)
            .ConfigureAwait(false);
        var roots = boundary.SealedSubtrees
            .Where(subtree => string.Equals(subtree.Kind, "fs", StringComparison.Ordinal))
            .Select(subtree => new SaveRoot(
                RootId(subtree.Prefix),
                Physical(subtree.Prefix),
                DisplayName(subtree.Prefix)))
            .ToArray();
        return new SaveSet(
            GameId,
            instance.Id,
            instance.DisplayName,
            instance.GameVersion,
            roots)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["loader"] = instance.Loader?.Uid ?? "vanilla",
                ["storageRoot"] = instance.StorageRoot,
            },
        };
    }

    private string Physical(string target) => Path.GetFullPath(
        Path.Combine(workspace.World, target.Replace('/', Path.DirectorySeparatorChar)));

    private static string RootId(string prefix) => prefix.Split('/').Last();

    private static string DisplayName(string prefix) => prefix.Split('/').Last() switch
    {
        "saves" => "Saves",
        "config" => "Config",
        "screenshots" => "Screenshots",
        "resourcepacks" => "Resource packs",
        "shaderpacks" => "Shader packs",
        var name => name,
    };
}
