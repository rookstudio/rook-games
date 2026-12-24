using Re.Abi;

namespace Re.Eco.Minecraft.Instances;

/// <summary>CRUD and selection for durable Minecraft instance descriptors.</summary>
internal sealed class MinecraftInstanceRegistry
{
    private const string SelectionKind = "eco:minecraft/selection";
    private const string SelectionId = "current";
    private readonly IStore _store;

    public MinecraftInstanceRegistry(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MinecraftInstance> CreateAsync(
        CreateMinecraftInstance request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var id = MinecraftInstanceRules.Slug(request.Id, nameof(request.Id));
        if (await _store.GetAsync<MinecraftInstance>(Entity(id), ct) is not null)
            throw new MinecraftInstanceAlreadyExistsException(id);

        // A create request may omit launch settings or the Java policy; the launcher's durable
        // per-game defaults fill exactly the missing half. Values the caller did supply always win,
        // so an explicit per-instance choice is never overwritten by a later defaults change.
        var launch = request.Launch;
        var java = request.Java;
        if (launch is null || java is null)
        {
            var defaults = await new MinecraftDefaultsRegistry(_store)
                .LoadAsync(ct).ConfigureAwait(false);
            launch ??= defaults.ToLaunchSettings();
            java ??= defaults.Java;
        }

        var instance = Build(
            request with { Launch = launch, Java = java },
            StorageRoot(id),
            adoptedLegacyLayout: false);
        await _store.SetAsync(Entity(id), instance, ct);
        return instance;
    }

    /// <summary>Replaces the user-pinned component list in one descriptor write. The game and
    /// loader roots are not part of this list; a caller that wants to change them uses the version
    /// or loader operations instead.</summary>
    public async Task<MinecraftInstance> SetComponentsAsync(
        string id,
        IReadOnlyList<MinecraftComponent> components,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(components);
        var current = await RequiredAsync(id, ct);
        var next = current with { Components = components.ToArray() };
        await _store.SetAsync(Entity(current.Id), next, ct);
        return next;
    }

    public Task<MinecraftInstance?> GetAsync(string id, CancellationToken ct = default) =>
        ResolveAsync(id, ct);

    public async Task<IReadOnlyList<MinecraftInstance>> ListAsync(CancellationToken ct = default)
    {
        var instances = new List<MinecraftInstance>();
        await foreach (var (_, instance) in _store.QueryAsync<MinecraftInstance>(ct))
            instances.Add(instance);
        return instances.OrderBy(instance => instance.Id, StringComparer.Ordinal).ToArray();
    }

    public async Task<MinecraftInstance> RenameAsync(
        string id,
        string displayName,
        CancellationToken ct = default)
    {
        var current = await RequiredAsync(id, ct);
        var renamed = current with
        {
            DisplayName = MinecraftInstanceRules.DisplayName(displayName, nameof(displayName)),
        };
        await _store.SetAsync(Entity(current.Id), renamed, ct);
        return renamed;
    }

    /// <summary>Replaces the optional group label and notes in one descriptor write. A blank value
    /// clears that field; the storage root, game pin and launch settings are untouched.</summary>
    public async Task<MinecraftInstance> SetOrganizationAsync(
        string id,
        string? group,
        string? notes,
        CancellationToken ct = default)
    {
        var current = await RequiredAsync(id, ct);
        var nextGroup = MinecraftInstanceRules.Group(group, nameof(group));
        var nextNotes = MinecraftInstanceRules.Notes(notes, nameof(notes));
        if (string.Equals(current.Group, nextGroup, StringComparison.Ordinal)
            && string.Equals(current.Notes, nextNotes, StringComparison.Ordinal))
            return current;

        var updated = current with { Group = nextGroup, Notes = nextNotes };
        await _store.SetAsync(Entity(current.Id), updated, ct);
        return updated;
    }

    /// <summary>Changes the game version and/or loader an instance pins. The install seal is
    /// cleared because the files that earned it belonged to the old version; user data, launch
    /// settings, mods, pack state and the storage root are deliberately kept, exactly like a manual
    /// version edit in a desktop launcher. The caller is expected to plan/install before launching.</summary>
    public async Task<MinecraftInstance> SetVersionAsync(
        string id,
        string gameVersion,
        MinecraftLoader? loader,
        CancellationToken ct = default)
    {
        var current = await RequiredAsync(id, ct);
        var version = MinecraftInstanceRules.MetadataId(gameVersion, nameof(gameVersion));
        var pinned = MinecraftInstanceRules.Loader(loader, nameof(loader));
        if (string.Equals(current.GameVersion, version, StringComparison.Ordinal)
            && Equals(current.Loader, pinned))
            return current;

        var updated = current with
        {
            GameVersion = version,
            Loader = pinned,
            Install = new MinecraftInstallState(),
        };
        await _store.SetAsync(Entity(current.Id), updated, ct);
        return updated;
    }

    /// <summary>Records or clears the modpack a successful import came from. Provenance only: the
    /// storage root, game pin, launch settings, install seal and active pack generation are
    /// untouched, so re-importing or updating a pack refreshes its identity without disturbing
    /// user data.</summary>
    public async Task<MinecraftInstance> SetPackAsync(
        string id,
        MinecraftPackProvenance? pack,
        CancellationToken ct = default)
    {
        var current = await RequiredAsync(id, ct);
        if (Equals(current.Pack, pack))
            return current;

        var updated = current with { Pack = pack };
        await _store.SetAsync(Entity(current.Id), updated, ct);
        return updated;
    }

    /// <summary>Atomically replaces the Java policy in one durable descriptor write.</summary>
    public async Task<MinecraftInstance> SetJavaAsync(
        string id,
        MinecraftJavaPolicy policy,
        CancellationToken ct = default)
    {
        MinecraftInstanceRules.Java(policy, nameof(policy));
        var current = await RequiredAsync(id, ct);
        var updated = current with { Java = policy };
        await _store.SetAsync(Entity(current.Id), updated, ct);
        return updated;
    }

    /// <summary>Atomically replaces the launch settings in one durable descriptor write. The caller
    /// supplies the whole settled record — a partial change is a read-modify-write over the current
    /// instance, so validation sees the full result rather than an isolated field.</summary>
    public async Task<MinecraftInstance> SetLaunchAsync(
        string id,
        MinecraftLaunchSettings settings,
        CancellationToken ct = default)
    {
        MinecraftInstanceRules.Launch(settings, nameof(settings));
        var current = await RequiredAsync(id, ct);
        var updated = current with { Launch = settings };
        await _store.SetAsync(Entity(current.Id), updated, ct);
        return updated;
    }

    /// <summary>Atomically replaces the editable organization, launch and Java policy of one
    /// existing instance in a single durable write. Everything is validated through the ecosystem
    /// rules before the write, so a refused edit changes nothing; fields outside the editor
    /// (components, pack provenance, install state, account, storage root, hooks and environment)
    /// and the active selection stay as stored.</summary>
    public async Task<MinecraftInstance> SetEditorAsync(
        string id,
        string displayName,
        string? group,
        string? notes,
        MinecraftLaunchSettings launch,
        MinecraftJavaPolicy java,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(displayName);
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(java);
        var name = MinecraftInstanceRules.DisplayName(displayName, nameof(displayName));
        var nextGroup = MinecraftInstanceRules.Group(group, nameof(group));
        var nextNotes = MinecraftInstanceRules.Notes(notes, nameof(notes));
        MinecraftInstanceRules.Launch(launch, nameof(launch));
        MinecraftInstanceRules.Java(java, nameof(java));
        if (java.Mode == MinecraftJavaMode.Explicit)
        {
            var target = java.Target ?? string.Empty;
            if (target.Length == 0
                || target.Any(char.IsControl)
                || !Path.IsPathFullyQualified(target))
                throw new ArgumentException(
                    "An explicit Java path must be an absolute path without control characters.",
                    nameof(java));
        }

        var current = await RequiredAsync(id, ct).ConfigureAwait(false);
        var updated = current with
        {
            DisplayName = name,
            Group = nextGroup,
            Notes = nextNotes,
            Launch = launch,
            Java = java,
        };
        await _store.SetAsync(Entity(current.Id), updated, ct).ConfigureAwait(false);
        return updated;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        var instance = await ResolveAsync(id, ct);
        if (instance is null)
            return false;

        await _store.DeleteAsync<MinecraftInstance>(Entity(instance.Id), ct);
        var selection = await SelectionAsync(ct);
        if (string.Equals(selection?.InstanceId, instance.Id, StringComparison.Ordinal))
            await _store.DeleteAsync<MinecraftInstanceSelection>(SelectionEntity(), ct);
        return true;
    }

    public async Task<MinecraftInstance> SelectAsync(string id, CancellationToken ct = default)
    {
        var instance = await RequiredAsync(id, ct);
        await _store.SetAsync(SelectionEntity(), new MinecraftInstanceSelection(instance.Id), ct);
        return instance;
    }

    public async Task<MinecraftInstance?> SelectedAsync(CancellationToken ct = default)
    {
        var selection = await SelectionAsync(ct);
        return selection is null
            ? null
            : await _store.GetAsync<MinecraftInstance>(Entity(selection.InstanceId), ct);
    }

    /// <summary>Creates a descriptor over an existing version-as-subject layout without moving it.</summary>
    public async Task<MinecraftInstance> AdoptLegacyAsync(
        string version,
        CancellationToken ct = default)
    {
        var id = MinecraftInstanceRules.Slug(version, nameof(version));
        var existing = await _store.GetAsync<MinecraftInstance>(Entity(id), ct);
        if (existing is not null)
            return existing;

        var request = new CreateMinecraftInstance(id, version, version);
        var adopted = Build(request, version, adoptedLegacyLayout: true);
        await _store.SetAsync(Entity(id), adopted, ct);
        return adopted;
    }

    private async Task<MinecraftInstance> RequiredAsync(string id, CancellationToken ct) =>
        await ResolveAsync(id, ct) ?? throw new MinecraftInstanceNotFoundException(id);

    /// <summary>Resolves a user-supplied name-or-id to the stored instance, or null when none
    /// matches. An exact, well-formed id that exists wins verbatim (so an adopted legacy id keeps
    /// its dotted form); otherwise the value is canonicalized the same way creation derives an id,
    /// so an instance is reachable by the name it was created with, not only its slug.</summary>
    private async Task<MinecraftInstance?> ResolveAsync(string id, CancellationToken ct)
    {
        if (MinecraftInstanceRules.IsSlug(id)
            && await _store.GetAsync<MinecraftInstance>(Entity(id), ct) is { } exact)
            return exact;

        string? canonical = null;
        try
        {
            canonical = MinecraftInstanceRules.Canonicalize(id, nameof(id));
        }
        catch (ArgumentException)
        {
            // A name with no ASCII letter or digit cannot canonicalize to a slug; fall through to
            // the display-name lookup so instances created with a hashed id stay reachable.
        }
        if (canonical is not null
            && await _store.GetAsync<MinecraftInstance>(Entity(canonical), ct) is { } slugged)
            return slugged;

        // A rename changes only the display name; the durable id and storage root stay put. Without
        // this fallback the new name would resolve nowhere and the instance would become reachable
        // only by an id the listing shows in a muted column.
        var named = (await ListAsync(ct))
            .Where(instance => string.Equals(
                instance.DisplayName, id, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (named.Length > 1)
        {
            throw new MinecraftInstanceAmbiguousException(
                id, named.Select(instance => instance.Id).ToArray());
        }
        return named.SingleOrDefault();
    }

    private Task<MinecraftInstanceSelection?> SelectionAsync(CancellationToken ct) =>
        _store.GetAsync<MinecraftInstanceSelection>(SelectionEntity(), ct);

    private static MinecraftInstance Build(
        CreateMinecraftInstance request,
        string storageRoot,
        bool adoptedLegacyLayout)
    {
        var id = MinecraftInstanceRules.Slug(request.Id, nameof(request.Id));
        var java = request.Java ?? new MinecraftJavaPolicy();
        var launch = request.Launch ?? new MinecraftLaunchSettings();
        MinecraftInstanceRules.Java(java, nameof(request.Java));
        MinecraftInstanceRules.Launch(launch, nameof(request.Launch));
        if (request.DesiredModRevision < 0)
            throw new ArgumentOutOfRangeException(
                nameof(request.DesiredModRevision), "A desired mod revision cannot be negative.");

        return new MinecraftInstance
        {
            Id = id,
            DisplayName = MinecraftInstanceRules.DisplayName(
                request.DisplayName, nameof(request.DisplayName)),
            Group = MinecraftInstanceRules.Group(request.Group, nameof(request.Group)),
            Notes = MinecraftInstanceRules.Notes(request.Notes, nameof(request.Notes)),
            GameVersion = MinecraftInstanceRules.MetadataId(
                request.GameVersion, nameof(request.GameVersion)),
            Loader = MinecraftInstanceRules.Loader(request.Loader, nameof(request.Loader)),
            StorageRoot = storageRoot,
            SelectedAccountId = request.SelectedAccountId,
            Java = java,
            Launch = launch,
            DesiredModRevision = request.DesiredModRevision,
            Pack = request.Pack,
            AdoptedLegacyLayout = adoptedLegacyLayout,
        };
    }

    private static EntityRef Entity(string id) => new(MinecraftInstance.ComponentId, id);

    private static EntityRef SelectionEntity() => new(SelectionKind, SelectionId);

    /// <summary>Where one instance's files live in the realm. Deliberately not the kind: the kind
    /// carries a colon (<c>eco:minecraft/instance</c>), and a colon in a materialized path is the
    /// classpath separator on Unix, so a world path built from it splits every <c>-cp</c> entry in
    /// half and the game loads nothing. The storage root is the same namespace with a
    /// filesystem-safe separator, kept stable so it is also what a launch and a boundary agree on.</summary>
    private static string StorageRoot(string id) =>
        $"eco.minecraft/instance/{id}";

    private sealed record MinecraftInstanceSelection(string InstanceId);
}
