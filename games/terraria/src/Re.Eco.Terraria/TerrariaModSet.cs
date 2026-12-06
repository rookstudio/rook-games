using Re.Abi;

namespace Re.Eco.Terraria;

/// <summary>The durable desired enabled-mod set for this profile, recorded by a mod command while
/// its apply is in flight. It is cleared once the apply succeeds; a bare reconcile with no pending
/// record converges to the file tModLoader itself maintains, so it can never overwrite an in-game
/// change the user made.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record TerrariaModSet
{
    internal const string ComponentId = "eco.terraria/mod-set";
    internal const int SchemaVersion = 1;

    /// <summary>The enabled internal mod names a command is converging to, already normalized by
    /// <see cref="TerrariaEnabledFile.Normalize"/>; null when no command is in flight.</summary>
    public IReadOnlyList<string>? Pending { get; init; }
}

/// <summary>Reads, records and clears the profile's pending desired mod set. The store is resolved
/// per call: a plugin registers before the host activates it, and only then does the host's
/// component store — the one that carries registered migrations and seals — become available.
/// Capturing the registration-time raw store would make the pending record invisible to the plan.</summary>
internal sealed class TerrariaModSetStore
{
    private readonly Func<IStore> _store;

    /// <summary>Creates a store over one fixed store, for callers that own it directly.</summary>
    public TerrariaModSetStore(IStore store)
        : this(() => store)
    {
    }

    /// <summary>Creates a store that resolves the active store for every operation.</summary>
    public TerrariaModSetStore(Func<IStore> store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>The recorded desired set, or null when no command is in flight.</summary>
    public async Task<IReadOnlyList<string>?> TryGetPendingAsync(CancellationToken ct) =>
        (await _store().GetAsync<TerrariaModSet>(Entity, ct).ConfigureAwait(false))?.Pending;

    /// <summary>Records the enabled set a command wants the profile to have.</summary>
    public Task SetAsync(IEnumerable<string> names, CancellationToken ct) =>
        _store().SetAsync(
            Entity,
            new TerrariaModSet { Pending = TerrariaEnabledFile.Normalize(names) },
            ct);

    /// <summary>Clears the pending record after a successful apply, so the next plan reads the file
    /// tModLoader maintains rather than this command's now-stale intent.</summary>
    public Task ClearAsync(CancellationToken ct) =>
        _store().DeleteAsync<TerrariaModSet>(Entity, ct);

    private static EntityRef Entity => new(TerrariaModSet.ComponentId, TerrariaPlugin.SubjectId);
}
