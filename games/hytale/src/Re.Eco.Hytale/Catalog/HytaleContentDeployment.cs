using Re.GameKit;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>The Hytale adapter over the game-neutral deployment engine. The durable
/// <see cref="HytaleContentLock"/> remains the metadata record (name, source, enabled state and
/// dependencies); the engine owns the files under <c>UserData/Mods</c>, including backups,
/// verification and crash recovery. Only catalog-managed file mods are desired; local mods stay
/// untracked and are never touched by a purge.</summary>
public sealed class HytaleContentDeployment(HytaleGame game) : IContentDeployment, IContentDeploymentIngest
{
    private const string EcosystemId = "eco:hytale";

    private readonly HytaleContentState _state = new(game.State);

    /// <inheritdoc />
    public string GameId => EcosystemId;

    /// <inheritdoc />
    public async Task<ContentDeploymentState> InspectAsync(
        string instanceId, bool deep = false, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var state = await Engine(instance).InspectAsync(instance.Id, deep, ct)
            .ConfigureAwait(false);
        var (_, status, detail) = _state.ReadWithStatus(instance.Id);
        return status is HytaleContentLockStatus.Corrupt or HytaleContentLockStatus.Unsupported
            ? state with { Warnings = [.. state.Warnings, detail ?? "The content lock is invalid."] }
            : state;
    }

    /// <inheritdoc />
    public async Task<ContentDeploymentPlan> PlanAsync(
        string instanceId,
        string method = ContentDeploymentMethods.Auto,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var document = await ReadDocumentAsync(instance, ct).ConfigureAwait(false);
        var desired = await DesiredAsync(instance, document, ct).ConfigureAwait(false);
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
        var document = await ReadDocumentAsync(instance, ct).ConfigureAwait(false);
        return await ApplyDocumentAsync(instance, document, request, progress, ct)
            .ConfigureAwait(false);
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
        var result = await Engine(instance).PurgeAsync(instance.Id, request, progress, ct)
            .ConfigureAwait(false);
        var (_, status, _) = _state.ReadWithStatus(instance.Id);
        if (status != HytaleContentLockStatus.Unsupported)
            _state.Write(instance.Id, HytaleContentLock.Empty);
        return result;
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

    /// <summary>Applies an updated lock document before it is durably written. The mods service
    /// calls this after download and after enable/disable/remove, so the engine owns the file
    /// effect and the lock records only metadata.</summary>
    internal async Task<ContentDeploymentResult> ApplyDocumentAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        ContentDeploymentRequest? request = null,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        var desired = await DesiredAsync(instance, document, ct).ConfigureAwait(false);
        var engine = Engine(instance);
        ContentDeploymentRequest confirmed;
        if (request is null)
        {
            const string method = ContentDeploymentMethods.Copy;
            var plan = await engine.PlanAsync(instance.Id, desired, method, ct)
                .ConfigureAwait(false);
            confirmed = new ContentDeploymentRequest(
                instance.Id,
                Confirmed: true,
                Method: method,
                ExpectedPlanHash: plan.PlanHash);
        }
        else
        {
            confirmed = request with { InstanceId = instance.Id };
        }
        return await engine.ApplyAsync(instance.Id, desired, confirmed, progress, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Adopts files written before this adapter existed. It is a no-op when the engine
    /// already has an ownership record; otherwise it writes the current lock's managed set through
    /// the engine once.</summary>
    internal async Task AdoptAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        CancellationToken ct = default)
    {
        var state = await Engine(instance).InspectAsync(instance.Id, deep: false, ct)
            .ConfigureAwait(false);
        if (state.Files.Any(file => file.EntryId is not null))
            return;
        await ApplyDocumentAsync(
                instance,
                document,
                request: null,
                progress: null,
                ct)
            .ConfigureAwait(false);
    }

    /// <summary>Materializes a verified download under the canonical cache name keyed by its
    /// digest. Observed downloads use a different cache name, so this makes the entry restorable
    /// by the adapter without a scan of sidecars.</summary>
    internal async Task<string> CanonicalizeAsync(
        string source,
        string sha256,
        string fileName,
        CancellationToken ct = default)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        var cache = Path.Combine(game.State.Root, "cache", "mods");
        var canonical = Path.Combine(cache, "sha256-" + sha256 + extension);
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(canonical), StringComparison.Ordinal)
            && File.Exists(canonical))
        {
            return canonical;
        }
        if (File.Exists(canonical))
            return canonical;

        var actual = await AtomicFile.Sha256Async(source, ct).ConfigureAwait(false);
        if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.HashMismatch,
                $"The downloaded file '{fileName}' does not match its recorded digest.");
        }

        Directory.CreateDirectory(cache);
        var temporary = canonical + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, canonical, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
        return canonical;
    }

    /// <summary>The actual file name one lock entry occupies.</summary>
    internal static string TargetName(HytaleContentEntry entry) =>
        entry.Enabled ? entry.FileName : entry.FileName + ".disabled";

    private async Task<IReadOnlyList<ContentDeploymentFile>> DesiredAsync(
        HytaleInstance instance,
        HytaleContentLock document,
        CancellationToken ct)
    {
        var mods = HytaleLayout.Mods(instance.UserDataDirectory);
        var cache = Path.Combine(game.State.Root, "cache", "mods");
        var desired = new List<ContentDeploymentFile>();
        foreach (var entry in document.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(entry.Source)
                || string.IsNullOrWhiteSpace(entry.ProjectId))
            {
                // Local entries are not the launcher's to remove or replace.
                continue;
            }
            if (!IsManagedEntryValid(entry))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.LockfileInvalid,
                    $"The Hytale content lock entry '{entry.FileName}' has no usable digest, "
                    + "size or file name; nothing is changed.");
            }

            var target = TargetName(entry);
            var source = await SourceAsync(entry, mods, cache, ct).ConfigureAwait(false);
            desired.Add(new ContentDeploymentFile(
                $"{entry.Source}:{entry.ProjectId}",
                new ContentFileTarget("mods", target),
                source,
                entry.Sha256,
                entry.SizeBytes,
                ContentDeploymentOrigins.Content));
        }

        return desired;
    }

    private static async Task<string> SourceAsync(
        HytaleContentEntry entry,
        string mods,
        string cache,
        CancellationToken ct)
    {
        var extension = Path.GetExtension(entry.FileName);
        var cached = Path.Combine(cache, "sha256-" + entry.Sha256 + extension);
        if (File.Exists(cached))
            return cached;

        var target = Path.Combine(mods, TargetName(entry));
        if (!File.Exists(target))
            return cached;

        var actual = await AtomicFile.Sha256Async(target, ct).ConfigureAwait(false);
        if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            return cached;

        Directory.CreateDirectory(cache);
        var temporary = cached + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            File.Copy(target, temporary, overwrite: false);
            File.Move(temporary, cached, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        return cached;
    }

    /// <summary>Removes one catalog-managed file by its on-disk name through the engine. Returns
    /// false when the name is not a managed lock entry, so the caller keeps the local path.</summary>
    internal async Task<bool> TryRemoveManagedAsync(
        string instanceId,
        string fileName,
        CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        var document = await ReadDocumentAsync(instance, ct).ConfigureAwait(false);
        var entries = document.Entries.ToList();
        var index = entries.FindIndex(entry =>
            !string.IsNullOrWhiteSpace(entry.Source)
            && !string.IsNullOrWhiteSpace(entry.ProjectId)
            && (string.Equals(entry.FileName, fileName, StringComparison.Ordinal)
                || string.Equals(TargetName(entry), fileName, StringComparison.Ordinal)));
        if (index < 0)
            return false;

        await AdoptAsync(instance, document, ct).ConfigureAwait(false);
        entries.RemoveAt(index);
        var updated = document with { Entries = entries };
        await ApplyDocumentAsync(instance, updated, request: null, progress: null, ct: ct).ConfigureAwait(false);
        _state.Write(instance.Id, updated);
        return true;
    }

    /// <summary>Forgets the engine record, journal and backups for an instance whose user data is
    /// about to be removed or whose id is about to be reused.</summary>
    internal async Task<bool> ForgetAsync(string instanceId, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(instanceId, ct).ConfigureAwait(false);
        return await Engine(instance).ForgetAsync(instance.Id, ct).ConfigureAwait(false);
    }

    private async Task<HytaleContentLock> ReadDocumentAsync(
        HytaleInstance instance,
        CancellationToken ct)
    {
        var (document, status, detail) = _state.ReadWithStatus(instance.Id);
        if (status is HytaleContentLockStatus.Corrupt or HytaleContentLockStatus.Unsupported)
        {
            throw new ContentCapabilityException(
                ContentDeploymentErrorCodes.LockfileInvalid,
                detail ?? "The Hytale content lock is invalid; nothing is changed.");
        }
        if (status == HytaleContentLockStatus.Missing)
        {
            // An engine record with no intent is not an empty set: refusing is the only way to
            // avoid treating a lost metadata file as "remove every managed mod".
            var state = await Engine(instance).InspectAsync(instance.Id, deep: false, ct)
                .ConfigureAwait(false);
            if (state.Files.Any(file => file.EntryId is not null))
            {
                throw new ContentCapabilityException(
                    ContentDeploymentErrorCodes.LockfileInvalid,
                    "The Hytale content lock is missing while deployment owns files; "
                    + "nothing is changed.");
            }
        }
        return document;
    }

    internal static bool IsManagedEntryValid(HytaleContentEntry entry)
    {
        var extension = Path.GetExtension(entry.FileName);
        return entry.Sha256 is { Length: 64 }
            && entry.Sha256.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')
            && entry.SizeBytes > 0
            && PathSafety.TryFileStem(entry.FileName, 200, out _)
            && (string.Equals(extension, ".jar", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".zip", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HytaleInstance> ResolveAsync(string? instanceId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Hytale deployment needs an instance id.");
        }

        try
        {
            return await game.InstanceByIdAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (HytaleInstanceNotFoundException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"No Hytale instance '{instanceId}'.");
        }
    }

    private ContentDeploymentEngine Engine(HytaleInstance instance) =>
        new(
            Path.Combine(game.State.Root, "deployment", instance.Id),
            new ContentDeploymentLayout(
                [new ContentRoot("mods", HytaleLayout.Mods(instance.UserDataDirectory))],
                [],
                CaseInsensitive: null,
                DefaultMethod: ContentDeploymentMethods.Copy));
}
