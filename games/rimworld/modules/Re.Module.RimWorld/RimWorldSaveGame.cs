using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's save capability. RimWorld has no launcher instance model, so its local
/// installation is one stable save set: the game's <c>Saves</c>, <c>Config</c> and
/// <c>Scenarios</c> subtrees under the resolved configuration root. The mod folder is deliberately
/// absent: mods are publisher-managed content, not personal save state. The platform engine owns
/// capture, manifests, restore confinement and safety snapshots; this adapter only states the
/// boundary the workspace already resolved.</summary>
internal sealed class RimWorldSaveGame(RimWorldWorkspace workspace) : ISaveGame
{
    /// <summary>The stable id of the one local save set. RimWorld has no instances, so a person
    /// names this installation rather than guessing a game-owned profile.</summary>
    internal const string LocalInstanceId = "local";

    internal const string GameIdentifier = RimWorldGameStatus.EcosystemId;

    /// <inheritdoc />
    public string GameId => GameIdentifier;

    /// <inheritdoc />
    public Task<IReadOnlyList<SaveSet>> ListAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var set = TryDescribe();
        return Task.FromResult<IReadOnlyList<SaveSet>>(
            set is null ? [] : [set]);
    }

    /// <inheritdoc />
    public Task<SaveSet?> GetAsync(string instanceId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(instanceId, LocalInstanceId, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<SaveSet?>(null);
        return Task.FromResult(TryDescribe());
    }

    private SaveSet? TryDescribe()
    {
        var install = workspace.ResolveInstall();
        // A game directory can be gone while the user's saves remain (uninstall, moved install).
        // The configuration root is the durable evidence; never invent roots outside it.
        if (!install.Found && !Directory.Exists(install.ConfigDir))
            return null;

        var config = install.ConfigDir;
        var roots = new[]
        {
            new SaveRoot("saves", Path.Combine(config, "Saves"), "Saves"),
            new SaveRoot("config", Path.Combine(config, "Config"), "Configuration"),
            new SaveRoot("scenarios", Path.Combine(config, "Scenarios"), "Scenarios"),
        };
        return new SaveSet(
            GameId,
            LocalInstanceId,
            "RimWorld",
            install.GameVersion,
            roots)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["source"] = install.Source,
                ["configRoot"] = config,
                ["gameDir"] = install.GameDir ?? string.Empty,
            },
        };
    }
}
