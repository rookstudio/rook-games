using Re.Abi;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.Eco.Minecraft.Worlds;
using Re.GameKit;
using Re.Product;

namespace Re.Eco.Minecraft.Instances;

/// <summary>What a copy carried besides the instance descriptor: the game directory and which
/// durable desired states were retargeted. A state whose paths cannot be rewritten is deliberately
/// left behind rather than copied pointing at the source instance.</summary>
internal sealed record MinecraftInstanceCopyResult(
    MinecraftInstance Instance,
    long Files,
    long Bytes,
    int SkippedLinks,
    bool Mods,
    bool Pack,
    bool ManagedJava,
    int Snapshots);

/// <summary>Copies one named instance into a new one: the descriptor, the complete game directory,
/// and the mod, pack, managed-Java and snapshot desired states. The copy is a new identity, never a
/// hard link or a shared storage root, so deleting or repairing one instance cannot reach the other.
/// A partially copied instance is rolled back from durable state and disk before the refusal returns.</summary>
internal sealed class MinecraftInstanceCopier(IStore store, MinecraftInstanceRegistry registry)
{
    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly MinecraftInstanceRegistry _registry =
        registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>Copies <paramref name="source"/> into <paramref name="targetId"/>. The caller has
    /// already resolved <paramref name="source"/>; the target id is canonicalized by the registry and
    /// an existing target is refused.</summary>
    public async Task<MinecraftInstanceCopyResult> CopyAsync(
        MinecraftInstance source,
        string targetId,
        string targetDisplayName,
        string worldRoot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetId);
        ArgumentException.ThrowIfNullOrWhiteSpace(worldRoot);

        var target = await _registry.CreateAsync(
            new CreateMinecraftInstance(
                targetId,
                targetDisplayName,
                source.GameVersion,
                source.Loader,
                source.SelectedAccountId,
                source.Java,
                source.Launch,
                source.DesiredModRevision,
                source.Pack,
                source.Group,
                source.Notes),
            ct).ConfigureAwait(false);

        string? ownedRoot = null;
        var copied = false;
        try
        {
            var sourceRoot = PathSafety.CombineWithin(worldRoot, source.StorageRoot);
            var targetRoot = PathSafety.CombineWithin(worldRoot, target.StorageRoot);
            if (Directory.Exists(targetRoot) || File.Exists(targetRoot))
                throw new IOException($"'{targetRoot}' already exists.");
            // A fresh instance is only a descriptor until first install. Never silently
            // turn a missing installed instance into an empty copy.
            var directory = new DirectoryCopyResult(0, 0, 0);
            if (Directory.Exists(sourceRoot))
            {
                ownedRoot = targetRoot;
                directory = await MinecraftWorlds.CopyAsync(sourceRoot, targetRoot, ct).ConfigureAwait(false);
            }
            else if (source.Install.ActiveSeal is not null || source.Install.PendingSeal is not null)
                throw new DirectoryNotFoundException(
                    $"Instance '{source.Id}' has no game directory at its storage root; repair it before copying.");
            if (source.Install != target.Install || source.Components.Count != 0)
            {
                target = target with { Install = source.Install, Components = source.Components };
                await _store.SetAsync(new EntityRef(MinecraftInstance.ComponentId, target.Id), target, ct)
                    .ConfigureAwait(false);
            }

            var mods = await CopyModsAsync(source.Id, target.Id, ct).ConfigureAwait(false);
            var pack = await CopyPackAsync(source.Id, target.Id, ct).ConfigureAwait(false);
            var java = await CopyJavaAsync(source, target, ct).ConfigureAwait(false);
            var snapshots = await CopySnapshotsAsync(source, target, ct).ConfigureAwait(false);
            copied = true;
            return new MinecraftInstanceCopyResult(
                target,
                directory.Files,
                directory.Bytes,
                directory.SkippedLinks,
                mods,
                pack,
                java,
                snapshots);
        }
        finally
        {
            if (!copied)
            {
                try
                {
                    await _registry.DeleteAsync(target.Id, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
                if (ownedRoot is not null && Directory.Exists(ownedRoot))
                    MinecraftWorlds.DeleteTree(ownedRoot);
                await CleanupStateAsync(target.Id, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private async Task CleanupStateAsync(string instanceId, CancellationToken ct)
    {
        try
        {
            await _store.DeleteAsync<MinecraftModDesiredState>(
                new EntityRef(MinecraftModDesiredState.ComponentId, instanceId), ct)
                .ConfigureAwait(false);
            await _store.DeleteAsync<MinecraftPackDesiredState>(
                new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId), ct)
                .ConfigureAwait(false);
            await _store.DeleteAsync<MinecraftManagedJavaState>(
                new EntityRef(MinecraftManagedJavaState.ComponentId, instanceId), ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }

        var snapshots = new List<string>();
        try
        {
            await foreach (var (_, snapshot) in _store.QueryAsync<SaveSnapshot>(ct)
                               .ConfigureAwait(false))
                if (string.Equals(snapshot.GameId, MinecraftPlugin.EcosystemId, StringComparison.Ordinal)
                    && string.Equals(snapshot.InstanceId, instanceId, StringComparison.Ordinal))
                    snapshots.Add(snapshot.Id);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return;
        }
        foreach (var id in snapshots)
        {
            try
            {
                await _store.DeleteAsync<SaveSnapshot>(
                    new EntityRef(SaveSnapshot.ComponentId, id), ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
        }
    }

    private async Task<bool> CopyModsAsync(string source, string target, CancellationToken ct)
    {
        var state = await _store.GetAsync<MinecraftModDesiredState>(
            new EntityRef(MinecraftModDesiredState.ComponentId, source), ct).ConfigureAwait(false);
        if (state is null)
            return false;
        await _store.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, target), state, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> CopyPackAsync(string source, string target, CancellationToken ct)
    {
        var state = await _store.GetAsync<MinecraftPackDesiredState>(
            new EntityRef(MinecraftPackDesiredState.ComponentId, source), ct).ConfigureAwait(false);
        if (state is null)
            return false;
        await _store.SetAsync(
            new EntityRef(MinecraftPackDesiredState.ComponentId, target), state, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Copies managed-Java desired state only when every durable target can be moved from
    /// the source instance root to the target root. A runtime selected for one instance points at
    /// that instance's confined tree; keeping it without rewriting would make the copy launch a
    /// runtime it does not own, so an unrewritable generation is left behind and the copy reports it.</summary>
    private async Task<bool> CopyJavaAsync(
        MinecraftInstance source,
        MinecraftInstance target,
        CancellationToken ct)
    {
        var state = await _store.GetAsync<MinecraftManagedJavaState>(
            new EntityRef(MinecraftManagedJavaState.ComponentId, source.Id), ct).ConfigureAwait(false);
        if (state is null)
            return false;
        if (state.Active is not null && !Retargets(state.Active, source.StorageRoot, target.StorageRoot))
            return false;
        if (state.Pending is not null && !Retargets(state.Pending, source.StorageRoot, target.StorageRoot))
            return false;

        var copied = state with
        {
            Active = state.Active is null ? null : Retarget(state.Active, source.StorageRoot, target.StorageRoot),
            Pending = state.Pending is null ? null : Retarget(state.Pending, source.StorageRoot, target.StorageRoot),
        };
        await _store.SetAsync(
            new EntityRef(MinecraftManagedJavaState.ComponentId, target.Id), copied, ct).ConfigureAwait(false);
        return true;
    }

    private async Task<int> CopySnapshotsAsync(
        MinecraftInstance source,
        MinecraftInstance target,
        CancellationToken ct)
    {
        var snapshots = new List<SaveSnapshot>();
        await foreach (var (_, snapshot) in _store.QueryAsync<SaveSnapshot>(ct).ConfigureAwait(false))
        {
            if (string.Equals(snapshot.GameId, MinecraftPlugin.EcosystemId, StringComparison.Ordinal)
                && string.Equals(snapshot.InstanceId, source.Id, StringComparison.Ordinal))
                snapshots.Add(snapshot);
        }

        var copied = 0;
        foreach (var snapshot in snapshots)
        {
            if (!snapshot.Entries.All(entry =>
                    entry.Target.StartsWith(source.StorageRoot + "/", StringComparison.Ordinal)))
                continue;
            var manifest = snapshot with
            {
                Id = $"{snapshot.GameId}:{target.Id}:{snapshot.SnapshotId}",
                InstanceId = target.Id,
                Entries = snapshot.Entries
                    .Select(entry => entry with
                    {
                        Target = target.StorageRoot + entry.Target[source.StorageRoot.Length..],
                    })
                    .ToArray(),
            };
            await _store.SetAsync(
                new EntityRef(SaveSnapshot.ComponentId, manifest.Id), manifest, ct).ConfigureAwait(false);
            copied++;
        }
        return copied;
    }

    private static bool Retargets(ManagedJavaGeneration generation, string from, string to) =>
        generation.GenerationTarget.StartsWith(from + "/", StringComparison.Ordinal)
        && generation.ExecutableTarget.StartsWith(from + "/", StringComparison.Ordinal)
        && generation.Artifacts.All(artifact =>
            artifact.Target.StartsWith(from + "/", StringComparison.Ordinal));

    private static ManagedJavaGeneration Retarget(
        ManagedJavaGeneration generation,
        string from,
        string to) => generation with
    {
        GenerationTarget = Move(generation.GenerationTarget, from, to),
        ExecutableTarget = Move(generation.ExecutableTarget, from, to),
        Artifacts = generation.Artifacts
            .Select(artifact => artifact with { Target = Move(artifact.Target, from, to) })
            .ToArray(),
    };

    private static string Move(string value, string from, string to) =>
        to + value[from.Length..];
}
