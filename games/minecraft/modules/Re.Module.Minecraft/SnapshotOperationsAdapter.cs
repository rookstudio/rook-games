using Re.Abi;
using Re.Module.Minecraft;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Snapshots;
using Re.Kernel;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Instance snapshot and restore, backed by one Minecraft plugin and the kernel content
/// store. A snapshot captures the instance's user-owned storage — the sealed subtrees the storage
/// boundary declares — into content-addressed blobs and records a durable manifest; a restore
/// materializes those blobs back into exactly those subtrees. Both need the workspace whose world
/// holds the files and whose store dedups them, so without one only a listing ships.</summary>
internal sealed class SnapshotProductPlugin(
    MinecraftPlugin minecraft,
    KernelWorkspace? workspace = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.snapshot");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ISnapshotOperations>(_ => new SnapshotOperationsAdapter(minecraft, workspace));
        builder.AddSnapshotCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Adapts snapshot capture, listing, and restore to product command results.</summary>
internal sealed class SnapshotOperationsAdapter(
    MinecraftPlugin minecraft,
    KernelWorkspace? workspace) : ISnapshotOperations
{
    private const string Algorithm = "sha256";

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
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> CreateAsync(
        SnapshotCreateInput input,
        CancellationToken ct)
    {
        if (workspace is null)
            return ProductCommandResult.Failure("Snapshots are not available in this build.");

        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var snapshot = await CaptureAsync(instance, input.Label, automatic: false, ct);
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
        var snapshots = await minecraft.SnapshotRegistry().ListAsync(instance.Id, ct);
        if (snapshots.Count == 0)
            return ProductCommandResult.Success("Snapshots", "none")
                with { Payload = new LauncherSnapshotList(instance.Id, []) };

        var fields = snapshots.Select(snapshot => new ResultField(
            snapshot.SnapshotId,
            $"{snapshot.CreatedUtc}; {snapshot.Entries.Count} files; "
            + Human(snapshot.Entries.Sum(entry => entry.Size))
            + (snapshot.Automatic ? "; automatic pre-restore" : string.Empty)
            + (snapshot.Label is null ? string.Empty : $"; {snapshot.Label}"))).ToArray();
        // The snapshot id already encodes its capture instant (yyyyMMdd-HHmmss), so a separate full
        // ISO Created column would only repeat it and overflow 80 columns; the flat fields still
        // carry the exact timestamp for --json.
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
        if (workspace is null)
            return ProductCommandResult.Failure("Snapshots are not available in this build.");

        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var registry = minecraft.SnapshotRegistry();
        var snapshot = await registry.GetAsync($"{instance.Id}:{input.Snapshot}", ct);
        if (snapshot is null)
            return ProductCommandResult.Failure(
                $"Instance '{instance.Id}' has no snapshot '{input.Snapshot}'.");

        var store = new ContentStore(workspace.Store);
        var missing = snapshot.Entries
            .Where(entry => !store.Has(BlobId.Parse(entry.Blob)))
            .ToArray();
        if (missing.Length != 0)
            return ProductCommandResult.Failure(
                $"Snapshot '{input.Snapshot}' cannot be restored: {missing.Length} of its "
                + $"{snapshot.Entries.Count} file(s) are no longer in the content store.");

        if (!input.Confirmed)
            return ProductCommandResult.Failure(
                $"Restoring '{input.Snapshot}' overwrites the current saves, config, screenshots "
                + "and resource packs of instance '" + instance.Id + "' with the snapshot's "
                + $"{snapshot.Entries.Count} file(s); re-run with --yes to proceed. A snapshot of "
                + "the current state is taken first, so a restore is itself reversible.");

        // A restore is reversible: capture the present state before overwriting it, so a person who
        // restores the wrong snapshot has the one this replaced. Recorded as automatic.
        var safety = await CaptureAsync(
            instance, $"before restore of {input.Snapshot}", automatic: true, ct);

        // Every write is confined to the instance's own sealed subtrees, resolved from the same
        // boundary the capture read. A manifest target that resolves outside them — a corrupt
        // record, a crafted '..' — is refused rather than written.
        var roots = await SealedRootsAsync(instance, ct);
        var restored = 0;
        foreach (var entry in snapshot.Entries)
        {
            var target = Confine(Physical(entry.Target), roots);
            store.Materialize(BlobId.Parse(entry.Blob), target, MaterializationPolicy.Default);
            restored++;
        }

        var fields = new[]
        {
            new ResultField("Restored", snapshot.SnapshotId),
            new ResultField("Instance", instance.Id),
            new ResultField("Files", restored.ToString()),
            new ResultField("Safety snapshot", safety.SnapshotId),
            new ResultField(
                "Note",
                "existing files were overwritten; files added since the snapshot were left in place"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Snapshot restored", fields),
            new LauncherSnapshotRestoreView(
                instance.Id, snapshot.SnapshotId, restored, safety.SnapshotId));
    }

    private async Task<ProductCommandResult> DeleteAsync(
        SnapshotDeleteInput input,
        CancellationToken ct)
    {
        var instance = await ResolveInstanceAsync(input.Instance, ct);
        var registry = minecraft.SnapshotRegistry();
        var id = $"{instance.Id}:{input.Snapshot}";
        var snapshot = await registry.GetAsync(id, ct);
        if (snapshot is null)
            return ProductCommandResult.Failure(
                $"Instance '{instance.Id}' has no snapshot '{input.Snapshot}'.");

        if (!input.Confirmed)
            return ProductCommandResult.Failure(
                $"Deleting '{input.Snapshot}' forgets this restore point for instance "
                + $"'{instance.Id}'; re-run with --yes. The captured bytes stay in the content "
                + "store until 'rl minecraft store collect' reclaims them.");

        await registry.DeleteAsync(id, ct);
        return ProductCommandResult.Success("Deleted", snapshot.SnapshotId)
            with
            {
                Payload = new LauncherSnapshotDeleteView(
                    instance.Id, snapshot.SnapshotId, Deleted: true),
            };
    }

    /// <summary>Projects one durable snapshot onto its payload shape. Bytes sum the manifest's
    /// entries, exactly as the flat Size field does.</summary>
    private static LauncherSnapshotView View(MinecraftSnapshot snapshot) => new(
        snapshot.SnapshotId,
        snapshot.InstanceId,
        snapshot.CreatedUtc,
        snapshot.Entries.Count,
        snapshot.Entries.Sum(entry => entry.Size),
        snapshot.Label,
        snapshot.Automatic);

    private async Task<MinecraftSnapshot> CaptureAsync(
        MinecraftInstance instance,
        string? label,
        bool automatic,
        CancellationToken ct)
    {
        var store = new ContentStore(workspace!.Store);
        var roots = await SealedRootsAsync(instance, ct);
        var entries = new List<MinecraftSnapshotEntry>();
        foreach (var (prefix, physicalRoot) in roots)
        {
            if (!Directory.Exists(physicalRoot))
                continue;

            foreach (var file in Directory.EnumerateFiles(
                         physicalRoot, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(physicalRoot, file).Replace(
                    Path.DirectorySeparatorChar, '/');
                var id = await AdmitCopyAsync(store, file, ct);
                entries.Add(new MinecraftSnapshotEntry(
                    $"{prefix}/{relative}", id.ToString(), new FileInfo(file).Length));
            }
        }

        var snapshotId = NewSnapshotId();
        var snapshot = new MinecraftSnapshot
        {
            Id = $"{instance.Id}:{snapshotId}",
            InstanceId = instance.Id,
            SnapshotId = snapshotId,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim(),
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            GameVersion = instance.GameVersion,
            Entries = entries.OrderBy(entry => entry.Target, StringComparer.Ordinal).ToArray(),
            Automatic = automatic,
        };
        await minecraft.SnapshotRegistry().SaveAsync(snapshot, ct);
        return snapshot;
    }

    // A snapshot id is the capture instant plus a short random tail, so two snapshots in one second
    // still get distinct ids and a listing sorts them by their ISO timestamp regardless.
    private static string NewSnapshotId() =>
        DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

    /// <summary>Digests a file and, only if the store does not already hold those bytes, copies it
    /// into a staged file the store then admits. The original is never consumed — it is a person's
    /// live world — and identical files across snapshots are stored once.</summary>
    private async Task<BlobId> AdmitCopyAsync(ContentStore store, string path, CancellationToken ct)
    {
        var id = await ContentStore.DigestAsync(path, Algorithm, ct);
        if (store.Has(id))
            return id;

        Directory.CreateDirectory(workspace!.Stage);
        var staged = Path.Combine(workspace.Stage, "snapshot-" + Guid.NewGuid().ToString("N"));
        File.Copy(path, staged);
        try
        {
            return await store.AdmitAsync(staged, Algorithm, ct);
        }
        catch
        {
            if (File.Exists(staged))
                File.Delete(staged);
            throw;
        }
    }

    private async Task<IReadOnlyList<(string Prefix, string Physical)>> SealedRootsAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var boundary = await minecraft.DescribeStorageAsync(
            new EntityRef(MinecraftPlugin.Kind, instance.Id), ct);
        return boundary.SealedSubtrees
            .Where(subtree => string.Equals(subtree.Kind, "fs", StringComparison.Ordinal))
            .Select(subtree => (subtree.Prefix, Physical(subtree.Prefix)))
            .ToArray();
    }

    private string Physical(string target) => Path.GetFullPath(
        Path.Combine(workspace!.World, target.Replace('/', Path.DirectorySeparatorChar)));

    internal static string Confine(
        string physical,
        IReadOnlyList<(string Prefix, string Physical)> roots)
    {
        var full = Path.GetFullPath(physical);
        foreach (var (_, root) in roots)
        {
            if (full == root
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return full;
        }

        throw new InvalidOperationException(
            $"Refusing to restore '{physical}': it resolves outside the instance's user-owned "
            + "storage, which a restore may never write past.");
    }

    private async Task<MinecraftInstance> ResolveInstanceAsync(string? requested, CancellationToken ct)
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
