using System.Collections.Concurrent;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's slice of the game-neutral deployment engine. Only publisher-owned pack
/// overrides that no other writer owns are engine-owned; mod generations, the mod tree projection,
/// pack downloads, resource packs, options and user-custody subtrees stay on their existing paths.
/// The pack desired state remains the intent record; the engine lockfile becomes the file owner.</summary>
internal sealed class MinecraftContentDeployment(
    Func<IStore> store,
    KernelWorkspace workspace,
    string stateRoot) : IContentDeployment, IContentDeploymentIngest
{
    private const string RootId = "instance";
    private readonly ConcurrentDictionary<string, (long Size, DateTime Modified, string Sha256)> _digests =
        new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string GameId => MinecraftPlugin.EcosystemId;

    /// <inheritdoc />
    public async Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await Engine(instance).InspectAsync(instance.Id, deep, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var desired = await DesiredAsync(instance, ct).ConfigureAwait(false);
        return await Engine(instance).PlanAsync(instance.Id, desired, method, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentResult> ApplyAsync(
        ContentDeploymentRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        var desired = await DesiredAsync(instance, ct).ConfigureAwait(false);
        return await Engine(instance).ApplyAsync(instance.Id, desired, request, progress, ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentIngestResult> IngestAsync(
        ContentDeploymentIngestRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        return await Engine(instance).IngestAsync(instance.Id, request, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentRecovery> RecoverAsync(
        string instanceId, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await Engine(instance).RecoverAsync(instance.Id, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentResult> PurgeAsync(
        ContentDeploymentPurgeRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var instance = await ResolveAsync(request.InstanceId, ct).ConfigureAwait(false);
        return await Engine(instance).PurgeAsync(instance.Id, request, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Drops the ownership record, journal and scratch backups before an instance's user
    /// data is deleted or its id reused.</summary>
    internal async Task<bool> ForgetAsync(string instanceId, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await ForgetAsync(instance, ct).ConfigureAwait(false);
    }

    /// <summary>Forgets by descriptor, so the call still works after the instance registry entry is
    /// deleted and before its storage tree is removed.</summary>
    internal Task<bool> ForgetAsync(MinecraftInstance instance, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return Engine(instance).ForgetAsync(instance.Id, ct);
    }

    private async Task<MinecraftInstance> ResolveAsync(string instanceId, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var instance = await new MinecraftInstanceRegistry(store()).GetAsync(instanceId, ct)
            .ConfigureAwait(false);
        return instance
            ?? throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No Minecraft instance matches '{instanceId}'.");
    }

    private ContentDeploymentEngine Engine(MinecraftInstance instance) =>
        new(
            Path.Combine(stateRoot, instance.Id),
            new ContentDeploymentLayout(
                [new ContentRoot(RootId, Path.Combine(workspace.World, instance.StorageRoot))],
                Ignored,
                CaseInsensitive: null,
                DefaultMethod: ContentDeploymentMethods.Copy));

    /// <summary>The same boundary the pack ownership predicate names. An ignored prefix is never
    /// scanned, tracked or removed by this deployment.</summary>
    private static readonly ContentFileTarget[] Ignored =
    [
        Ignore("mods"), Ignore("mod-generations"), Ignore("saves"), Ignore("config"),
        Ignore("screenshots"), Ignore("resourcepacks"), Ignore("shaderpacks"), Ignore("logs"),
        Ignore("crash-reports"), Ignore("libraries"), Ignore("assets"), Ignore("versions"),
        Ignore("runtime"), Ignore("options.txt"), Ignore("servers.dat"),
        Ignore("usercache.json"), Ignore("launcher_profiles.json"),
    ];

    private static ContentFileTarget Ignore(string path) => new(RootId, path);

    private async Task<IReadOnlyList<ContentDeploymentFile>> DesiredAsync(
        MinecraftInstance instance,
        CancellationToken ct)
    {
        var state = await new MinecraftPackRegistry(store(), new MinecraftInstanceRegistry(store()))
            .GetAsync(instance.Id, ct)
            .ConfigureAwait(false);
        var recipe = state?.Pending ?? state?.Active;
        if (recipe is null)
        {
            var current = await Engine(instance).InspectAsync(instance.Id, deep: false, ct)
                .ConfigureAwait(false);
            if (current.Files.Any(file => file.EntryId is not null))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.LockfileInvalid,
                    "The pack desired state is missing while deployment owns files; "
                    + "nothing is changed.");
            }
            return [];
        }
        if (recipe.Overrides.Count == 0)
            return [];

        var content = new ContentStore(workspace.StoreRoots);
        var files = new List<ContentDeploymentFile>();
        foreach (var item in recipe.Overrides)
        {
            if (item.Custody != PackOverrideCustody.PublisherOwned
                || !MinecraftPackOwnership.IsEngineDeploymentTarget(item.Target))
            {
                continue;
            }

            var blob = BlobId.Parse(item.Promise);
            var source = content.PathOf(blob);
            if (!File.Exists(source))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.SourceMissing,
                    $"The pack override '{item.Target}' has no stored bytes; import the pack again.");
            }
            var sha256 = await Sha256Async(source, ct).ConfigureAwait(false);
            files.Add(new ContentDeploymentFile(
                $"pack:{recipe.Generation}:{item.Target}",
                new ContentFileTarget(RootId, item.Target),
                source,
                sha256,
                item.ExactSize,
                ContentDeploymentOrigins.Content));
        }
        return files;
    }

    /// <summary>Hashes a sealed store blob once per (size, mtime). A content-addressed blob is
    /// immutable, so this is the same value a full read would produce.</summary>
    private async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        var info = new FileInfo(path);
        var key = path;
        if (_digests.TryGetValue(key, out var cached)
            && cached.Size == info.Length
            && cached.Modified == info.LastWriteTimeUtc)
        {
            return cached.Sha256;
        }
        var sha = await AtomicFile.Sha256Async(path, ct).ConfigureAwait(false);
        _digests[key] = (info.Length, info.LastWriteTimeUtc, sha);
        return sha;
    }
}
