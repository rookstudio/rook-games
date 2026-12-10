using Re.Abi;
using Re.Eco.Minecraft;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Content-store maintenance, backed by one Minecraft plugin and the kernel content store.
/// Its one use case is collection: reclaim the blobs no installed instance, imported pack, resolved
/// mod set, managed runtime, or snapshot still names. The store keeps no provenance — it holds bytes
/// under an address and nothing about who wanted them — so the reachable set is computed by the
/// ecosystem that does know, and the store only removes what that set leaves out. Without a workspace
/// there is no store to collect, so the command reports that and does nothing.</summary>
internal sealed class StoreProductPlugin(
    MinecraftPlugin minecraft,
    KernelWorkspace? workspace = null,
    IContentReferences? references = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.store");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IStoreOperations>(
            _ => new StoreOperationsAdapter(minecraft, workspace, references));
        builder.AddCommandsFromAssembly(
            typeof(StoreProductPlugin).Assembly, typeof(IStoreOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Adapts content-store collection to product command results. Collection is an
/// over-approximating mark-and-sweep: the ecosystem names every blob a launch, repair or restore can
/// still reach, and every stored blob outside that set is reclaimable. It is safe by default —
/// without <c>--yes</c> it only reports what it would reclaim — and fail-closed: if the reachable set
/// cannot be fully derived, nothing is deleted, because a blob wrongly judged unreachable is an
/// address that stops naming its content, which is worse than a cache that never shrinks.</summary>
internal sealed class StoreOperationsAdapter(
    MinecraftPlugin minecraft,
    KernelWorkspace? workspace,
    IContentReferences? references) : IStoreOperations
{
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
                ("store.collect", StoreCollectInput value) => await CollectAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Store operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> CollectAsync(
        StoreCollectInput input,
        CancellationToken ct)
    {
        if (workspace is null)
            return ProductCommandResult.Failure("The content store is not available in this build.");

        var store = new ContentStore(workspace.StoreRoots, workspace.StoreCapacities ?? []);

        // Fail closed: the reachable set is what protects live content, so if it cannot be derived —
        // a cold metadata cache with no network, a half-configured instance — collect nothing rather
        // than delete against a set that might be missing a blob the world still needs. Platform
        // save snapshots are references the ecosystem cannot see, so they are unioned in before the
        // sweep; a reference source that throws aborts the whole collection.
        var reachablePromises = await minecraft.ReachableContentAddressesAsync(ct);
        var reachable = reachablePromises
            .Select(promise => BlobId.TryParse(promise, out var id) ? id : (BlobId?)null)
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToHashSet();
        if (references is not null)
        {
            foreach (var reference in await references.ListReferencedAsync(ct).ConfigureAwait(false))
            {
                if (BlobId.TryParse(reference, out var id))
                    reachable.Add(id);
            }
        }

        var collectable = store.Enumerate()
            .Where(id => !reachable.Contains(id))
            .ToArray();
        var reclaimable = collectable.Sum(id => Length(store.PathOf(id)));

        if (collectable.Length == 0)
        {
            var clean = new[]
            {
                new ResultField("Collected", "0"),
                new ResultField("Reachable", reachable.Count.ToString()),
                new ResultField(
                    "Note", "every stored blob is still reachable; nothing to collect"),
            };
            return new RichProductResult(
                true, clean, ProductPresentation.Panel("Store collection", clean),
                new LauncherStoreCollectionView(
                    input.Confirmed,
                    reachable.Count,
                    Collectable: 0,
                    ReclaimableBytes: 0,
                    Collected: 0,
                    ReclaimedBytes: 0,
                    NothingToCollect: true));
        }

        if (!input.Confirmed)
        {
            var dryRun = new[]
            {
                new ResultField("Collectable", collectable.Length.ToString()),
                new ResultField("Reclaimable", Human(reclaimable)),
                new ResultField("Reachable", reachable.Count.ToString()),
                new ResultField(
                    "Note",
                    $"a dry run: re-run with --yes to delete {collectable.Length} unreachable "
                    + "blob(s). Reachable blobs are never touched."),
            };
            return new RichProductResult(
                true, dryRun, ProductPresentation.Panel("Store collection (dry run)", dryRun),
                new LauncherStoreCollectionView(
                    Confirmed: false,
                    reachable.Count,
                    collectable.Length,
                    reclaimable,
                    Collected: 0,
                    ReclaimedBytes: 0,
                    NothingToCollect: false));
        }

        var collected = 0;
        var reclaimed = 0L;
        foreach (var id in collectable)
        {
            ct.ThrowIfCancellationRequested();
            var length = Length(store.PathOf(id));
            if (store.Collect(id))
            {
                collected++;
                reclaimed += length;
            }
        }

        var swept = new[]
        {
            new ResultField("Collected", collected.ToString()),
            new ResultField("Reclaimed", Human(reclaimed)),
            new ResultField("Reachable", reachable.Count.ToString()),
        };
        return new RichProductResult(
            true, swept, ProductPresentation.Panel("Store collection", swept),
            new LauncherStoreCollectionView(
                input.Confirmed,
                reachable.Count,
                collectable.Length,
                reclaimable,
                collected,
                reclaimed,
                NothingToCollect: false));
    }

    private static long Length(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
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
