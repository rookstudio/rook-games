using Re.Eco.Sunrise;
using Re.Product;

namespace Re.Module.Sunrise;

/// <summary>Sunrise's save surface: the instance's <c>saves/</c> folder, the exact directory the
/// storage boundary already seals. Worlds are the only verified user-owned directory root the
/// game writes; <c>options.txt</c> is a file, which the current save contract cannot express, and
/// is left out rather than smuggled in as a directory.</summary>
internal sealed class SunriseSaveGame(SunriseState state) : ISaveGame
{
    /// <inheritdoc />
    public string GameId => SunriseGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default)
    {
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        return instances.Select(Describe).ToArray();
    }

    /// <inheritdoc />
    public async Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default)
    {
        var instances = await state.ReadAsync(ct).ConfigureAwait(false);
        return SunriseTargets.TryFind(instances, instanceId, out var instance)
            ? Describe(instance)
            : null;
    }

    private static SaveSet Describe(SunriseLocalInstance instance) =>
        new(
            SunriseGameStatus.EcosystemId,
            instance.Id,
            instance.Name,
            null,
            [new SaveRoot("saves", Path.GetFullPath(Path.Combine(instance.Home, "saves")), "Saves")],
            Retention: 10)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kind"] = instance.Kind,
                ["home"] = instance.Home,
            },
        };
}
