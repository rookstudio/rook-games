using System.Collections.Concurrent;
using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's slice of the game-neutral deployment engine. Publisher-owned pack overrides
/// that no other writer owns are engine-owned, and so is <c>mods/</c> for the loaders that scan it
/// (Forge, NeoForge, LiteLoader): their effective mod generation and fetched pack jars are delivered
/// there by the engine so add/update/remove converge. A knot loader's <c>mods/</c>, resource packs,
/// options and user-custody subtrees stay on their existing paths. The pack and mod desired states
/// remain the intent records; the engine lockfile becomes the file owner.</summary>
internal sealed class MinecraftContentDeployment(
    Func<IStore> store,
    KernelWorkspace workspace,
    string stateRoot) : IContentDeployment, IContentDeploymentIngest, IMinecraftArchiveDeployment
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
        var desired = await DesiredAsync(
                instance, ct, tolerateMissingModSources: true, materializeSources: false)
            .ConfigureAwait(false);
        var state = await Engine(instance).InspectAsync(instance.Id, deep, ct)
            .ConfigureAwait(false);
        return desired.Warnings.Count == 0
            ? state
            : state with { Warnings = [.. state.Warnings, .. desired.Warnings] };
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var desired = await DesiredAsync(instance, ct, materializeSources: false)
            .ConfigureAwait(false);
        var plan = await Engine(instance).PlanAsync(instance.Id, desired.Files, method, ct)
            .ConfigureAwait(false);
        return desired.Warnings.Count == 0
            ? plan
            : plan with { Warnings = [.. plan.Warnings, .. desired.Warnings] };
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
        var result = await Engine(instance)
            .ApplyAsync(instance.Id, desired.Files, request, progress, ct)
            .ConfigureAwait(false);
        return desired.Warnings.Count == 0
            ? result
            : result with { Warnings = [.. result.Warnings, .. desired.Warnings] };
    }

    /// <summary>Applies an installer's approved files as one desired set with the pack and mod
    /// generations. A separate desired set would retire the other writers' owned files, so the
    /// installer's bytes are merged here instead. They carry the external origin, which makes a
    /// later pack or mod apply leave them in place rather than treat their absence as removal.</summary>
    async Task<ContentDeploymentResult> IMinecraftArchiveDeployment.ApplyArchiveAsync(
        string instanceId,
        IReadOnlyList<ContentDeploymentFile> files,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var desired = await DesiredAsync(instance, ct).ConfigureAwait(false);
        var merged = new Dictionary<string, ContentDeploymentFile>(StringComparer.Ordinal);
        foreach (var file in desired.Files)
            merged[Key(file.Target)] = file;
        foreach (var file in files)
        {
            if (!merged.TryAdd(Key(file.Target), file))
            {
                throw new ContentCapabilityException(
                    ContentInstallErrorCodes.DuplicateTarget,
                    $"The archive target '{file.Target.RelativePath}' is already claimed by "
                    + $"'{merged[Key(file.Target)].EntryId}'.");
            }
        }

        var deploymentFiles = merged.Values.ToArray();
        var engine = Engine(instance, allowsArchiveInstallRoots: true);
        var plan = await engine.PlanAsync(
                instance.Id, deploymentFiles, ContentDeploymentMethods.Copy, ct)
            .ConfigureAwait(false);
        var applied = await engine.ApplyAsync(
                instance.Id,
                deploymentFiles,
                new ContentDeploymentRequest(
                    instance.Id,
                    Confirmed: true,
                    Method: ContentDeploymentMethods.Copy,
                    ExpectedPlanHash: plan.PlanHash),
                progress,
                ct)
            .ConfigureAwait(false);
        return desired.Warnings.Count == 0
            ? applied
            : applied with { Warnings = [.. applied.Warnings, .. desired.Warnings] };
    }

    private static string Key(ContentFileTarget target) =>
        target.RootId + "\u0000" + target.RelativePath;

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

    private ContentDeploymentEngine Engine(
        MinecraftInstance instance,
        bool allowsArchiveInstallRoots = false) =>
        new(
            Path.Combine(stateRoot, instance.Id),
            new ContentDeploymentLayout(
                [new ContentRoot(RootId, Path.Combine(workspace.World, instance.StorageRoot))],
                IgnoredFor(allowsArchiveInstallRoots),
                CaseInsensitive: null,
                DefaultMethod: ContentDeploymentMethods.Copy));

    /// <summary>The same boundary the pack ownership predicate names. An ignored prefix is never
    /// scanned, tracked or removed by this deployment. <c>mods/</c> is not ignored: the engine owns
    /// only the exact files a pack or a Forge-family generation names, so a user-dropped jar in a
    /// Fabric instance stays untracked and untouched while a stale pack jar can be retired.
    /// <c>resourcepacks/</c> and <c>shaderpacks/</c> stay ignored for pack and mod applies because
    /// the direct pack surface and the person own them; an archive install opens exactly those two
    /// prefixes for the approved files, which are recorded as adopted external bytes.</summary>
    private static IReadOnlyList<ContentFileTarget> IgnoredFor(bool allowsArchiveInstallRoots)
    {
        var ignored = new List<ContentFileTarget>
        {
            Ignore("mod-generations"), Ignore("saves"), Ignore("config"),
            Ignore("screenshots"), Ignore("logs"), Ignore("crash-reports"),
            Ignore("libraries"), Ignore("assets"), Ignore("versions"), Ignore("runtime"),
            Ignore("options.txt"), Ignore("servers.dat"), Ignore("usercache.json"),
            Ignore("launcher_profiles.json"),
        };
        if (!allowsArchiveInstallRoots)
        {
            ignored.Add(Ignore("resourcepacks"));
            ignored.Add(Ignore("shaderpacks"));
        }
        return ignored;
    }

    private static ContentFileTarget Ignore(string path) => new(RootId, path);

    /// <summary>The desired files and the advisories the engine itself cannot see: an entry whose
    /// source has not been fetched yet, or two intent records claiming one target.</summary>
    private sealed record DesiredState(
        IReadOnlyList<ContentDeploymentFile> Files,
        IReadOnlyList<string> Warnings);

    private async Task<DesiredState> DesiredAsync(
        MinecraftInstance instance,
        CancellationToken ct,
        bool tolerateMissingModSources = false,
        bool materializeSources = true)
    {
        var packState = await new MinecraftPackRegistry(
                store(), new MinecraftInstanceRegistry(store()))
            .GetAsync(instance.Id, ct)
            .ConfigureAwait(false);
        var pack = packState?.Pending ?? packState?.Active;
        if (pack is null)
        {
            // The pack intent record is the only thing that can account for a pack override the
            // engine already owns. A mod generation is accounted for separately below, so only a
            // pack-owned path makes a missing record a refusal.
            var current = await Engine(instance).InspectAsync(instance.Id, deep: false, ct)
                .ConfigureAwait(false);
            if (current.Files.Any(file => file.EntryId is not null
                && MinecraftPackOwnership.IsEngineDeploymentTarget(file.Target.RelativePath)))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.LockfileInvalid,
                    "The pack desired state is missing while deployment owns pack files; "
                    + "nothing is changed.");
            }
        }

        var root = Path.Combine(workspace.World, instance.StorageRoot);
        var files = new Dictionary<string, ContentDeploymentFile>(StringComparer.Ordinal);
        var warnings = new List<string>();

        if (ModGeneration.ScansModsDirectory(instance.Loader?.Uid))
        {
            var modState = await store()
                .GetAsync<MinecraftModDesiredState>(
                    new EntityRef(MinecraftModDesiredState.ComponentId, instance.Id), ct)
                .ConfigureAwait(false);
            var lockState = modState?.Pending ?? modState?.Active;
            foreach (var item in lockState?.Recipe.Items ?? [])
            {
                var relative = "mods/" + Path.GetFileName(item.Target);
                var source = Path.Combine(root, item.Target);
                if (!File.Exists(source))
                {
                    if (tolerateMissingModSources)
                    {
                        warnings.Add(
                            $"The mod generation file '{item.Target}' has not been fetched yet; "
                            + $"'{relative}' is not claimed until it is.");
                        continue;
                    }
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.SourceMissing,
                        $"The mod generation file '{item.Target}' is not present; reconcile the "
                        + "instance before applying the mods directory.");
                }

                var sha256 = PromiseSha256(item.Promise)
                    ?? await Sha256Async(source, ct).ConfigureAwait(false);
                Add(new ContentDeploymentFile(
                    $"mod:{lockState!.Recipe.Generation}:{relative}",
                    new ContentFileTarget(RootId, relative),
                    source,
                    sha256,
                    item.ExactSize,
                    ContentDeploymentOrigins.Content),
                    "mod generation");
            }
        }

        if (pack is not null)
        {
            var content = materializeSources
                ? new ContentStore(workspace.StoreRoots)
                : ContentStore.OpenExisting(workspace.StoreRoots);
            foreach (var item in pack.Overrides)
            {
                if (item.Custody != PackOverrideCustody.PublisherOwned
                    || !MinecraftPackOwnership.IsEngineDeploymentTarget(item.Target))
                {
                    continue;
                }

                var source = content.PathOf(BlobId.Parse(item.Promise));
                if (!File.Exists(source))
                {
                    throw new ContentCapabilityException(
                        ContentDeploymentErrorCodes.SourceMissing,
                        $"The pack override '{item.Target}' has no stored bytes; import the pack "
                        + "again.");
                }
                Add(new ContentDeploymentFile(
                    $"pack:{pack.Generation}:{item.Target}",
                    new ContentFileTarget(RootId, item.Target),
                    source,
                    await Sha256Async(source, ct).ConfigureAwait(false),
                    item.ExactSize,
                    ContentDeploymentOrigins.Content),
                    "pack override");
            }

            // A pack download under mods/ is fetched into place by reconciliation before this
            // deployment runs. It is adopted here for every loader so a later pack generation that
            // no longer names it can remove the stale jar; a knot loader's managed generation lives
            // under mod-generations and is untouched. An unfetched source is not an ownership claim.
            if (pack.Downloads.Any(download => download.Target
                    .Replace('\\', '/').TrimStart('/')
                    .StartsWith("mods/", StringComparison.Ordinal)))
            {
                foreach (var download in pack.Downloads)
                {
                    var relative = download.Target.Replace('\\', '/').TrimStart('/');
                    if (!relative.StartsWith("mods/", StringComparison.Ordinal))
                        continue;
                    if (files.ContainsKey(relative))
                    {
                        warnings.Add(
                            $"The pack download '{relative}' collides with a mod generation entry; "
                            + "the mod generation entry owns it.");
                        continue;
                    }
                    var source = Path.Combine(root, relative);
                    if (!File.Exists(source))
                    {
                        warnings.Add(
                            $"The pack download '{relative}' has not been fetched yet; it is not "
                            + "claimed until it is.");
                        continue;
                    }
                    var sha256 = await Sha256Async(source, ct).ConfigureAwait(false);
                    // Inspect and Plan must not write. They name the fetched path itself, which
                    // exists and has the declared size, while an apply first admits it under the
                    // content store's address so the engine never links from the path it backs up.
                    var sourcePath = materializeSources
                        ? await StoredSourceAsync(source, sha256, root, content, ct)
                            .ConfigureAwait(false)
                        : source;
                    Add(new ContentDeploymentFile(
                        $"pack:{pack.Generation}:{relative}",
                        new ContentFileTarget(RootId, relative),
                        sourcePath,
                        sha256,
                        download.ExactSize,
                        ContentDeploymentOrigins.Content),
                        "pack download");
                }
            }
        }

        return new DesiredState([.. files.Values], warnings);

        void Add(ContentDeploymentFile file, string origin)
        {
            var relative = file.Target.RelativePath;
            if (files.TryAdd(relative, file))
                return;
            warnings.Add(
                $"Two {origin} entries target '{relative}'; '{files[relative].EntryId}' is kept.");
        }
    }

    /// <summary>The store blob holding <paramref name="sha256"/>, admitting the downloaded file
    /// there first when it is absent. A pack download lands directly in the instance's
    /// <c>mods/</c>, so pointing the engine at that same path would make it back the file up and
    /// then try to link from the path it just moved. A staging copy admits the bytes under the
    /// store's address; the instance path stays where reconciliation put it.</summary>
    private static async Task<string> StoredSourceAsync(
        string source,
        string sha256,
        string instanceRoot,
        ContentStore content,
        CancellationToken ct)
    {
        var blob = new BlobId("sha256", sha256);
        var stored = content.PathOf(blob);
        if (File.Exists(stored))
            return stored;

        var stagingRoot = Path.Combine(instanceRoot, "mod-generations", ".deployment-admission");
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        try
        {
            File.Copy(source, staging, overwrite: false);
            var admitted = await content.AdmitAsync(staging, "sha256", ct).ConfigureAwait(false);
            return content.PathOf(admitted);
        }
        finally
        {
            if (File.Exists(staging))
                File.Delete(staging);
        }
    }

    /// <summary>The SHA-256 a mod generation item already promises, when that is its preferred
    /// digest. Reusing it avoids re-reading a jar the reconciliation just verified; any other
    /// algorithm falls back to hashing the source.</summary>
    private static string? PromiseSha256(string promise)
    {
        const string Prefix = "sha256:";
        if (!promise.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var digest = promise[Prefix.Length..].ToLowerInvariant();
        return digest.Length == 64 && digest.All(Uri.IsHexDigit) ? digest : null;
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
