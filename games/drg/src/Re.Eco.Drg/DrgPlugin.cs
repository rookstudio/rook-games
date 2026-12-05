using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Drg;

/// <summary>DRG's ecosystem plugin. It owns the profile kind and the storage boundary; the pak
/// integrator is deliberately an explicit command rather than a kernel-reconciled plan, because the
/// game is Steam-owned and the only durable product is one patch pak plus small profile documents.
/// Steam owns install, updates, Proton and the process.</summary>
public sealed class DrgPlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.drg");

    /// <summary>This ecosystem's name for one DRG mod profile.</summary>
    public const string Kind = "eco:drg/profile";

    private readonly DrgLayout _layout;

    /// <summary>Creates the ecosystem over one layout.</summary>
    public DrgPlugin(DrgLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <summary>The layout this plugin describes.</summary>
    public DrgLayout Layout => _layout;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(Kind, [], "Deep Rock Galactic mod profile"));
        builder.Export<IStorageBoundaryProvider>(
            _ => new DrgStorageBoundaryProvider(_layout));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
