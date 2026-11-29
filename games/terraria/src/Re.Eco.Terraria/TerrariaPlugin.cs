using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Terraria;

/// <summary>Terraria's ecosystem plugin. It owns the per-user tModLoader data root: the kernel may
/// converge the mod set under it, and the save subtrees inside it are declared sealed so no plan can
/// reach a user's worlds or players. Steam still owns the game binaries, updates and the process;
/// none of that is claimed here.</summary>
public sealed class TerrariaPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.terraria");

    /// <summary>This ecosystem's own name for a Terraria profile. Opaque to the platform.</summary>
    public const string Kind = "eco:terraria/profile";

    /// <summary>The single per-user profile this launcher serves.</summary>
    public const string SubjectId = "local";

    private readonly TerrariaLayout _layout;
    private readonly TerrariaModSetStore _modSet;

    /// <summary>Creates the ecosystem over one discovered layout and the durable store its desired
    /// mod set lives in.</summary>
    /// <param name="layout">The per-user data root tModLoader reads.</param>
    /// <param name="store">The product store that holds the desired enabled-mod set.</param>
    public TerrariaPlugin(TerrariaLayout layout, IStore store)
    {
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        ArgumentNullException.ThrowIfNull(store);
        _modSet = new TerrariaModSetStore(store);
    }

    /// <summary>The durable desired mod set this plugin plans against, shared with the module's
    /// mod-file apply so both halves read and write one state.</summary>
    internal TerrariaModSetStore ModSet => _modSet;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Reconcilable],
                DisplayName: "Terraria profile"));
        builder.Component<TerrariaModSet>();
        builder.Export<IStorageBoundaryProvider>(
            _ => new TerrariaStorageBoundaryProvider(_layout));
        builder.Export<IReconcilable>(_ => new TerrariaPlan(_layout, _modSet));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
