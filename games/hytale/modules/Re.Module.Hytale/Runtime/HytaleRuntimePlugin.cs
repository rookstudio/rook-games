using Re.Abi;
using Re.Eco.Hytale;

namespace Re.Module.Hytale;

/// <summary>The optional Hytale runtime and package surface: a managed Temurin 25 install and the
/// portable instance packages. It is a separate plugin so the core module keeps its own command
/// list and the parent decides when the extra surface is registered.</summary>
public sealed class HytaleRuntimePlugin : IPlugin
{
    /// <summary>This product surface's identity.</summary>
    public static readonly PluginId Id = new("re.product.hytale.runtime");

    private readonly HytaleRuntimeProvisioner _runtime;
    private readonly HytaleInstancePackage _packages;

    /// <summary>Creates the surface over an already-wired runtime provisioner and package
    /// service. The installer parameter keeps the module contract uniform; package imports own
    /// their installer through <see cref="HytaleInstancePackage"/>.</summary>
    public HytaleRuntimePlugin(
        HytaleGame game,
        HytaleRuntimeProvisioner runtime,
        HytaleInstancePackage packages,
        HytaleInstaller installer,
        bool machineReadable)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(installer);
        _runtime = runtime;
        _packages = packages;
    }

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Export<IHytaleRuntimeOperations>(
            _ => new HytaleRuntimeOperations(_runtime, _packages));
        builder.AddHytaleRuntimeCommands();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
