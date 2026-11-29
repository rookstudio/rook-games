using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Valheim;

/// <summary>Valheim as a platform ecosystem: it declares the profile kind it owns, the storage it
/// needs, how one profile converges, and how the local game starts. It holds no capability and
/// opens no file itself; the kernel journals every profile write and the launch goes through the
/// process supervisor. Steam install/update and the Steam launch handoff stay with Steam.</summary>
public sealed class ValheimPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.valheim");

    /// <summary>This ecosystem's own name for one modded Valheim profile.</summary>
    public const string Kind = "eco:valheim/profile";

    private readonly ValheimPlan _plan;
    private readonly ValheimLaunch _launch;
    private readonly ValheimStorageBoundaryProvider _storage;

    /// <summary>Creates the ecosystem over one layout and its read-only game discovery.</summary>
    public ValheimPlugin(
        ValheimLayout layout,
        ValheimGame game,
        Func<bool>? isGameRunning = null,
        ValheimPlan? plan = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(game);
        _plan = plan ?? new ValheimPlan(layout);
        _launch = new ValheimLaunch(game, isGameRunning);
        _storage = new ValheimStorageBoundaryProvider(layout);
    }

    /// <summary>The planner a command prepares its resolved file content on.</summary>
    public ValheimPlan Plan => _plan;

    /// <summary>The local launch, so a product command can preview the exact invocation.</summary>
    public ValheimLaunch Launch => _launch;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Reconcilable, Aspects.Launchable],
                "Valheim profile"));
        builder.Export<IStorageBoundaryProvider>(_ => _storage);
        builder.Export<IReconcilable>(_ => _plan);
        builder.Export<ILaunchable>(_ => _launch);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
