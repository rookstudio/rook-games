using Re.Abi;
using Re.Application.Saving;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Instance save snapshots over the platform engine. The engine owns capture, the
/// content-addressed manifest, restore confinement, confirmation, safety snapshots and retention;
/// this adapter resolves the Minecraft instance and projects the engine's records onto the stable
/// command payloads.</summary>
internal sealed class SnapshotProductPlugin(
    MinecraftPlugin minecraft,
    MinecraftSaveGame saves,
    KernelWorkspace workspace) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.snapshot");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ISnapshotOperations>(_ =>
            new SnapshotOperationsAdapter(minecraft, saves, workspace));
        builder.AddCommandsFromAssembly(
            typeof(SnapshotProductPlugin).Assembly, typeof(ISnapshotOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Adapts platform save snapshots to product command results.</summary>
internal sealed class SnapshotOperationsAdapter(
    MinecraftPlugin minecraft,
    ISaveGame saveGame,
    KernelWorkspace workspace) : ISnapshotOperations
{
    private readonly SaveSnapshotWorkflow _workflow =
        new(() => minecraft.ActiveStore, workspace);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("snapshot.create", SnapshotCreateInput value) => await CreateAsync(value, ct),
                ("snapshot.list", SnapshotListInput value) => await ListAsync(value, ct),
                ("snapshot.restore", SnapshotRestoreInput value) => await RestoreAsync(value, ct),
                ("snapshot.delete", SnapshotDeleteInput value) => await DeleteAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Snapshot operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (SaveException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> CreateAsync(
        SnapshotCreateInput input,
        CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var capture = await _workflow.CaptureAsync(saveGame, instance.Id, input.Label, ct: ct);
        var snapshot = capture.Snapshot;
        var fields = new[]
        {
            new ResultField("Snapshot", snapshot.SnapshotId),
            new ResultField("Instance", instance.Id),
            new ResultField("Label", snapshot.Label ?? "—"),
            new ResultField("Files", snapshot.Entries.Count.ToString()),
            new ResultField("Size", Human(snapshot.Entries.Sum(entry => entry.Size))),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Snapshot created", fields),
            View(snapshot));
    }

    private async Task<ProductCommandResult> ListAsync(
        SnapshotListInput input,
        CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var snapshots = await _workflow.ListAsync(saveGame, instance.Id, ct);
        if (snapshots.Count == 0)
            return ProductCommandResult.Success("Snapshots", "none")
                with { Payload = new LauncherSnapshotList(instance.Id, []) };

        var fields = snapshots.Select(snapshot => new ResultField(
            snapshot.SnapshotId,
            $"{snapshot.CreatedUtc}; {snapshot.Entries.Count} files; "
            + Human(snapshot.Entries.Sum(entry => entry.Size))
            + (snapshot.Automatic ? "; automatic pre-restore" : string.Empty)
            + (snapshot.Label is null ? string.Empty : $"; {snapshot.Label}"))).ToArray();
        var view = ProductPresentation.Table(
            $"Snapshots of {instance.Id}",
            ["Snapshot", "Files", "Size", "Note"],
            snapshots.Select(snapshot => new[]
            {
                ProductPresentation.Cell(snapshot.SnapshotId),
                ProductPresentation.Cell(snapshot.Entries.Count.ToString()),
                ProductPresentation.Cell(
                    Human(snapshot.Entries.Sum(entry => entry.Size)), Emphasis.Muted),
                snapshot.Automatic
                    ? ProductPresentation.Cell("automatic pre-restore", Emphasis.Warning)
                    : ProductPresentation.Cell(snapshot.Label),
            }));
        return new RichProductResult(
            true, fields, view,
            new LauncherSnapshotList(instance.Id, snapshots.Select(View).ToArray()));
    }

    private async Task<ProductCommandResult> RestoreAsync(
        SnapshotRestoreInput input,
        CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var restore = await _workflow.RestoreAsync(
            saveGame, instance.Id, input.Snapshot, input.Confirmed, ct);
        var fields = new[]
        {
            new ResultField("Restored", restore.SnapshotId),
            new ResultField("Instance", restore.InstanceId),
            new ResultField("Files", restore.Files.ToString()),
            new ResultField("Safety snapshot", restore.SafetySnapshot),
            new ResultField(
                "Note",
                "existing files were overwritten; files added since the snapshot were left in place"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Snapshot restored", fields),
            new LauncherSnapshotRestoreView(
                restore.InstanceId, restore.SnapshotId, restore.Files, restore.SafetySnapshot));
    }

    private async Task<ProductCommandResult> DeleteAsync(
        SnapshotDeleteInput input,
        CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var snapshot = await _workflow.DeleteAsync(
            saveGame, instance.Id, input.Snapshot, input.Confirmed, ct);
        return ProductCommandResult.Success("Deleted", snapshot.SnapshotId)
            with
            {
                Payload = new LauncherSnapshotDeleteView(
                    instance.Id, snapshot.SnapshotId, Deleted: true),
            };
    }

    private static LauncherSnapshotView View(SaveSnapshot snapshot) => new(
        snapshot.SnapshotId,
        snapshot.InstanceId,
        snapshot.CreatedUtc,
        snapshot.Entries.Count,
        snapshot.Entries.Sum(entry => entry.Size),
        snapshot.Label,
        snapshot.Automatic);

    private async Task<MinecraftInstance> ResolveInstanceAsync(
        string? requested,
        CancellationToken ct)
    {
        var registry = minecraft.InstanceRegistry();
        if (!string.IsNullOrWhiteSpace(requested))
            return await registry.GetAsync(requested, ct)
                ?? throw new MinecraftInstanceNotFoundException(requested);

        return await registry.SelectedAsync(ct)
            ?? throw new MinecraftInstanceNotFoundException(
                "no instance selected; pass one or select it with 'rl minecraft instance use'");
    }

    private static string Human(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.0} {units[unit]}";
    }
}
