using Re.Abi;
using Re.Application;
using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>The separate Hytale catalog product surface. It owns search, exact-file plans,
/// consented catalog installs, updates and local enable/disable, and exports the catalog use cases
/// beside the existing instance and mod commands.</summary>
public sealed class HytaleCatalogPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.product.hytale.catalog");

    private readonly HytaleGame _game;
    private readonly HytaleCatalogClient _catalog;

    /// <summary>Creates the catalog surface over the module's game and one catalog client.</summary>
    public HytaleCatalogPlugin(
        HytaleGame game,
        HytaleCatalogClient catalog,
        bool machineReadable,
        IProgress<OperationProgress>? progress = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        MachineReadable = machineReadable;
        Progress = progress;
    }

    /// <summary>Whether the host asked for machine-readable output.</summary>
    public bool MachineReadable { get; }

    /// <summary>The host's live operation progress sink, when one is attached.</summary>
    public IProgress<OperationProgress>? Progress { get; }

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Export<IHytaleCatalogOperations>(
            _ => new HytaleCatalogOperations(_game, _catalog, Progress));
        builder.AddHytaleCatalogCommands();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
