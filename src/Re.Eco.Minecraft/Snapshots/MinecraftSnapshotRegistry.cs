using Re.Abi;

namespace Re.Eco.Minecraft.Snapshots;

/// <summary>Durable metadata for instance snapshots: create, list, read and delete the manifest
/// records. The bytes are the content store's; this only owns the record that points at them.</summary>
internal sealed class MinecraftSnapshotRegistry
{
    private readonly IStore _store;

    public MinecraftSnapshotRegistry(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Records a completed snapshot manifest under its durable key.</summary>
    public async Task SaveAsync(MinecraftSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await _store.SetAsync(Entity(snapshot.Id), snapshot, ct).ConfigureAwait(false);
    }

    /// <summary>Reads one snapshot by its full <c>{instanceId}:{snapshotId}</c> key, or null.</summary>
    public Task<MinecraftSnapshot?> GetAsync(string id, CancellationToken ct = default) =>
        _store.GetAsync<MinecraftSnapshot>(Entity(id), ct);

    /// <summary>Lists one instance's snapshots, newest capture first.</summary>
    public async Task<IReadOnlyList<MinecraftSnapshot>> ListAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        var snapshots = new List<MinecraftSnapshot>();
        await foreach (var (_, snapshot) in _store.QueryAsync<MinecraftSnapshot>(ct))
        {
            if (string.Equals(snapshot.InstanceId, instanceId, StringComparison.Ordinal))
                snapshots.Add(snapshot);
        }

        return snapshots
            .OrderByDescending(snapshot => snapshot.CreatedUtc, StringComparer.Ordinal)
            .ThenBy(snapshot => snapshot.SnapshotId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Deletes one snapshot's manifest. True if it existed. The content-store blobs it
    /// referenced are left as honestly addressed cache entries — a snapshot no manifest names is
    /// unreachable, so 'rl minecraft store collect' reclaims its now-orphaned bytes on its next run.</summary>
    public Task<bool> DeleteAsync(string id, CancellationToken ct = default) =>
        _store.DeleteAsync<MinecraftSnapshot>(Entity(id), ct);

    private static EntityRef Entity(string id) => new(MinecraftSnapshot.ComponentId, id);
}
