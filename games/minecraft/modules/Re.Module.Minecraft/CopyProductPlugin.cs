using Re.Abi;
using Re.Vocab.Core;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Kernel;
using Re.Module.Sdk;

namespace Re.Module.Minecraft;

/// <summary>Copies one instance, its whole game directory and its desired state into a new identity,
/// so a person can branch a working pack without touching the original.</summary>
internal interface IInstanceCopyOperations : IProductOperations;

/// <summary>Copies a Minecraft instance.</summary>
[Payload(typeof(MinecraftInstanceCopyView))]
[Command("re.product/minecraft.instance.copy", Summary = "Copy a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Description =
        "Copy an instance's descriptor, game directory, mods, pack, managed Java selection and "
        + "snapshots into a new instance. The copy is independent: repairing or deleting one never "
        + "reaches the other.",
    Examples = new[] { "rl minecraft instance copy MyPack MyPack-copy" })]
internal sealed class InstanceCopyCommand(IInstanceCopyOperations service)
    : ProductCommand<IInstanceCopyOperations, InstanceCopyInput>(service, "instance.copy");

/// <summary>Input for copying an instance. The new name becomes both the display name and the
/// canonical id (as <c>instance create</c> does), so a copy is addressable without a second step.</summary>
public sealed record InstanceCopyInput(
    [property: Argument("instance", help: "The instance to copy (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("name", help: "Name for the copied instance.")]
    string Name,
    [property: Flag("--select", help: "Select the copy as the default instance after it is made.")]
    bool Select = false);

/// <summary>The copy result as a typed payload.</summary>
internal sealed record MinecraftInstanceCopyView(
    string Source,
    string Instance,
    string Name,
    long Files,
    long Bytes,
    int SkippedLinks,
    bool Mods,
    bool Pack,
    bool ManagedJava,
    int Snapshots);

internal sealed class CopyProductPlugin(
    KernelWorkspace? workspace,
    InstanceIconStore? icons = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.instance-copy");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IInstanceCopyOperations>(_ =>
            new CopyOperationsAdapter(Store(), workspace, icons));
        builder.AddCommandsFromAssembly(
            typeof(CopyProductPlugin).Assembly, typeof(IInstanceCopyOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft instance-copy store is not active.");
}

internal sealed class CopyOperationsAdapter(
    IStore store,
    KernelWorkspace? workspace,
    InstanceIconStore? icons) : IInstanceCopyOperations
{
    private readonly MinecraftInstanceRegistry _instances = new(store);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (operation != "instance.copy" || input is not InstanceCopyInput copy)
            return ProductCommandResult.Failure(
                $"Instance copy operation '{operation}' is not available in this build.");
        try
        {
            return await CopyAsync(copy, ct).ConfigureAwait(false);
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> CopyAsync(
        InstanceCopyInput input,
        CancellationToken ct)
    {
        if (workspace is null)
            return ProductCommandResult.Failure(
                "Copying an instance needs a kernel workspace.");
        var source = await _instances.GetAsync(input.Instance, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var targetId = MinecraftInstanceRules.Canonicalize(input.Name, nameof(input.Name));
        if (string.Equals(source.Id, targetId, StringComparison.Ordinal))
            return ProductCommandResult.Failure(
                "A copy needs a different name from the instance being copied.");

        var copier = new MinecraftInstanceCopier(store, _instances);
        var result = await copier.CopyAsync(
            source, targetId, input.Name, workspace.World, ct).ConfigureAwait(false);
        icons?.Copy(source.Id, result.Instance.Id);
        if (input.Select || await _instances.SelectedAsync(ct).ConfigureAwait(false) is null)
            await _instances.SelectAsync(result.Instance.Id, ct).ConfigureAwait(false);

        var fields = new[]
        {
            new ResultField("Source", source.Id),
            new ResultField("Instance", result.Instance.Id),
            new ResultField("Name", result.Instance.DisplayName),
            new ResultField("Minecraft", result.Instance.GameVersion),
            new ResultField("Files", result.Files.ToString()),
            new ResultField("Size", Human(result.Bytes)),
            new ResultField("Skipped links", result.SkippedLinks.ToString()),
            new ResultField("Mods", result.Mods ? "copied" : "none"),
            new ResultField("Pack", result.Pack ? "copied" : "none"),
            new ResultField("Managed Java", result.ManagedJava ? "copied" : "none"),
            new ResultField("Snapshots", result.Snapshots.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Instance copied", fields),
            new MinecraftInstanceCopyView(
                source.Id,
                result.Instance.Id,
                result.Instance.DisplayName,
                result.Files,
                result.Bytes,
                result.SkippedLinks,
                result.Mods,
                result.Pack,
                result.ManagedJava,
                result.Snapshots));
    }

    private static string Human(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}
