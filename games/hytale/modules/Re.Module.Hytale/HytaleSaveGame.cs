using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's save capability: the instance's user-owned saves, expressed as an absolute
/// root with a stable id. The platform owns capture, restore and retention; this adapter only
/// resolves the same boundary the storage declaration already protects.</summary>
internal sealed class HytaleSaveGame(HytaleGame game) : ISaveGame
{
    /// <inheritdoc />
    public string GameId => HytaleGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var sets = new List<SaveSet>(document.Instances.Count);
        foreach (var instance in document.Instances)
        {
            ct.ThrowIfCancellationRequested();
            sets.Add(Describe(instance));
        }

        return sets;
    }

    /// <inheritdoc />
    public async Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var instance = document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, instanceId, StringComparison.Ordinal));
        return instance is null ? null : Describe(instance);
    }

    private static SaveSet Describe(HytaleInstance instance)
    {
        var saves = Path.GetFullPath(HytaleLayout.Saves(instance.UserDataDirectory));
        return new SaveSet(
            HytaleGameStatus.EcosystemId,
            instance.Id,
            instance.Name,
            instance.VersionName ?? instance.Build,
            [new SaveRoot("saves", saves, "Saves")],
            Retention: 10)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["branch"] = instance.Branch,
                ["build"] = instance.Build ?? "latest",
                ["source"] = instance.Source,
                ["userData"] = instance.UserDataDirectory,
            },
        };
    }
}
