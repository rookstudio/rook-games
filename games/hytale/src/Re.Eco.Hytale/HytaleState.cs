using System.Text.Json;
using Re.Abi;

namespace Re.Eco.Hytale;

/// <summary>Reads and writes the module's durable state as one entity per instance and profile,
/// plus one small index document for selection and display order. Mutating one instance therefore
/// cannot rewrite or lose another instance. An old whole-document <c>state.json</c> is imported
/// once, kept beside the store as <c>state.json.bak</c>, split into entities, and never written
/// again.</summary>
public sealed class HytaleState
{
    /// <summary>The stable kind the retired whole-document state and the current index live under.
    /// It stays public for migration tests and older stores.</summary>
    internal const string StoreKind = "hytale.state";

    /// <summary>The entity kind one instance row lives under.</summary>
    internal const string InstanceStoreKind = "hytale.instance";

    /// <summary>The entity kind one profile row lives under.</summary>
    internal const string ProfileStoreKind = "hytale.profile";

    private const int CurrentSchema = 3;
    private const int PreviousSchema = 2;
    private const int LegacySchema = 1;

    private static readonly EntityRef IndexEntity = new(StoreKind, "index");
    private static readonly EntityRef LegacyStateEntity = new(StoreKind, "root");
    private static readonly JsonSerializerOptions LegacyOptions = new(JsonSerializerDefaults.Web);

    private readonly IStore _store;
    private readonly IStoreAtomic _atomic;
    private readonly string _statePath;

    /// <summary>Creates the state over one atomic store and one launcher data root.</summary>
    public HytaleState(IStore store, string root)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _store = store;
        _atomic = store as IStoreAtomic
            ?? throw new InvalidOperationException(
                "Hytale state needs the launcher's atomic store (IStoreAtomic).");
        Root = Path.GetFullPath(root);
        InstancesRoot = Path.Combine(Root, "instances");
        _statePath = Path.Combine(Root, "state.json");
    }

    /// <summary>The module's launcher-owned root.</summary>
    public string Root { get; }

    /// <summary>Where launcher-owned instance user data lives.</summary>
    public string InstancesRoot { get; }

    /// <summary>The retired state file, imported once for migration.</summary>
    public string StatePath => _statePath;

    /// <summary>The preserved copy of the retired state file, when one was imported.</summary>
    public string BackupPath => _statePath + ".bak";

    /// <summary>The user-data root a launcher-owned instance uses.</summary>
    public string OwnedUserData(string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        return Path.Combine(InstancesRoot, instanceId, "UserData");
    }

    /// <summary>Reads the current state, importing and splitting a legacy document on first use.</summary>
    public Task<HytaleStateDocument> ReadAsync(CancellationToken ct = default) =>
        ReadCoreAsync(ct);

    /// <summary>Adds one instance and optionally selects it.</summary>
    public async Task<HytaleInstance> AddInstanceAsync(
        HytaleInstance instance,
        bool select,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (read.Instances.Any(item => string.Equals(
            item.Id, instance.Id, StringComparison.Ordinal)))
        {
            throw new HytaleException($"An instance with id '{instance.Id}' exists.");
        }
        if (read.Instances.Any(item => string.Equals(
            item.Name, instance.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HytaleInstanceNameConflictException(instance.Name);
        }
        if (read.Instances.Any(item => string.Equals(
            item.GameDirectory, instance.GameDirectory, StringComparison.Ordinal)))
        {
            throw new HytaleException(
                $"The game directory '{instance.GameDirectory}' is already registered.");
        }

        var entity = new HytaleInstanceState(CurrentSchema, instance);
        var added = await _atomic.TryAddAsync(InstanceEntity(instance.Id), entity, ct)
            .ConfigureAwait(false);
        if (!added.Written)
        {
            if (added.Status == StoreWriteStatus.TypeMismatch)
            {
                throw new HytaleException(
                    $"The Hytale instance address for '{instance.Id}' is occupied by another type.");
            }
            var existing = await _store.GetAsync<HytaleInstanceState>(
                InstanceEntity(instance.Id), ct).ConfigureAwait(false);
            if (existing?.Value is not { } existingValue || !existingValue.Equals(instance))
            {
                throw new HytaleException($"An instance with id '{instance.Id}' exists.");
            }
        }

        try
        {
            await UpdateIndexAsync(
                index => AddInstanceToIndex(index, instance, select),
                ct).ConfigureAwait(false);
        }
        catch
        {
            await _store.DeleteAsync<HytaleInstanceState>(InstanceEntity(instance.Id), ct)
                .ConfigureAwait(false);
            throw;
        }

        return instance;
    }

    /// <summary>Selects an instance by id or unique display name.</summary>
    public async Task<HytaleInstance> SelectInstanceAsync(
        string idOrName,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveInstance(read, idOrName);
        await UpdateIndexAsync(
            index => index with { SelectedInstanceId = found.Id },
            ct).ConfigureAwait(false);
        return found;
    }

    /// <summary>Removes one instance record; owned user data and a copied game tree can be deleted
    /// explicitly.</summary>
    public async Task<bool> RemoveInstanceAsync(
        string idOrName,
        bool deleteUserData,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveInstance(read, idOrName);
        if (deleteUserData)
        {
            DeleteOwnedUserData(found);
            DeleteOwnedGameTree(found);
        }

        var remaining = read.Instances
            .Where(item => !string.Equals(item.Id, found.Id, StringComparison.Ordinal))
            .Select(item => item.Id)
            .ToArray();
        await _store.DeleteAsync<HytaleInstanceState>(InstanceEntity(found.Id), ct)
            .ConfigureAwait(false);
        await UpdateIndexAsync(
            index => RemoveInstanceFromIndex(index, found, remaining),
            ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Renames one instance without changing its id, user data or play time.</summary>
    public async Task<HytaleInstance> RenameInstanceAsync(
        string id,
        string name,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var clean = CleanInstanceName(name);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var current = read.Instances.FirstOrDefault(item => string.Equals(
            item.Id, id, StringComparison.Ordinal))
            ?? throw new HytaleInstanceNotFoundException(id);
        if (string.Equals(current.Name, clean, StringComparison.Ordinal))
            return current;

        var updated = await UpdateInstanceEntityAsync(
            id,
            instance => instance with { Name = clean },
            ct).ConfigureAwait(false);
        try
        {
            await UpdateIndexAsync(
                index => RenameInstanceInIndex(index, current, clean),
                ct).ConfigureAwait(false);
        }
        catch
        {
            await UpdateInstanceEntityAsync(
                id,
                _ => current,
                ct).ConfigureAwait(false);
            throw;
        }

        return updated;
    }

    /// <summary>Sets or clears one instance's free-form notes. Null or blank clears them.</summary>
    public Task<HytaleInstance> SetInstanceNotesAsync(
        string id,
        string? notes,
        CancellationToken ct = default) =>
        UpdateInstanceAsync(
            id,
            instance => instance with { Notes = CleanNotes(notes) },
            ct);

    /// <summary>Sets or clears one instance's description. Null or blank clears it.</summary>
    public Task<HytaleInstance> SetInstanceDescriptionAsync(
        string id,
        string? description,
        CancellationToken ct = default) =>
        UpdateInstanceAsync(
            id,
            instance => instance with { Description = CleanNotes(description) },
            ct);

    /// <summary>Sets one launch environment variable. Names are portable environment identifiers;
    /// values are single-line and bounded so a preview or log cannot be split by a newline.</summary>
    public Task<HytaleInstance> SetInstanceEnvironmentAsync(
        string id,
        string name,
        string value,
        CancellationToken ct = default)
    {
        var key = CleanEnvironmentName(name);
        var clean = CleanEnvironmentValue(value);
        return UpdateInstanceAsync(
            id,
            instance =>
            {
                var environment = instance.Environment is null
                    ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : new Dictionary<string, string>(instance.Environment, StringComparer.Ordinal);
                environment[key] = clean;
                return instance with { Environment = environment };
            },
            ct);
    }

    /// <summary>Removes one environment variable, or every variable when the name is null.</summary>
    public Task<HytaleInstance> ClearInstanceEnvironmentAsync(
        string id,
        string? name,
        CancellationToken ct = default) =>
        UpdateInstanceAsync(
            id,
            instance =>
            {
                if (string.IsNullOrWhiteSpace(name))
                    return instance with { Environment = null };
                var key = CleanEnvironmentName(name);
                if (instance.Environment is null)
                    return instance;
                var environment = new Dictionary<string, string>(
                    instance.Environment, StringComparer.Ordinal);
                environment.Remove(key);
                return instance with
                {
                    Environment = environment.Count == 0 ? null : environment,
                };
            },
            ct);

    /// <summary>Stores the absolute path of the instance's launcher-owned icon. Null clears it;
    /// file copying and format validation belong to <see cref="HytaleGame"/>.</summary>
    public Task<HytaleInstance> SetInstanceIconPathAsync(
        string id,
        string? iconPath,
        CancellationToken ct = default) =>
        UpdateInstanceAsync(
            id,
            instance => instance with
            {
                IconPath = string.IsNullOrWhiteSpace(iconPath)
                    ? null
                    : Path.GetFullPath(iconPath.Trim()),
            },
            ct);

    /// <summary>Moves one instance to a zero-based position in the durable display order. Only the
    /// small index document is rewritten; instance rows are untouched.</summary>
    public async Task<IReadOnlyList<HytaleInstance>> ReorderInstanceAsync(
        string id,
        int position,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var current = read.Instances.FirstOrDefault(item => string.Equals(
            item.Id, id, StringComparison.Ordinal))
            ?? throw new HytaleInstanceNotFoundException(id);

        var ordered = read.Instances.ToList();
        ordered.RemoveAll(item => string.Equals(item.Id, current.Id, StringComparison.Ordinal));
        ordered.Insert(Math.Clamp(position, 0, ordered.Count), current);
        var ids = ordered.Select(item => item.Id).ToArray();
        await UpdateIndexAsync(
            index => index with { InstanceOrder = ids },
            ct).ConfigureAwait(false);
        return ordered;
    }

    /// <summary>Records a per-launch Java override, or clears it with null/empty.</summary>
    public async Task<HytaleInstance> SetInstanceJavaAsync(
        string idOrName,
        string? javaExecutable,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveInstance(read, idOrName);
        var java = string.IsNullOrWhiteSpace(javaExecutable)
            ? null
            : Path.GetFullPath(javaExecutable.Trim());
        return await UpdateInstanceEntityAsync(
            found.Id,
            instance => instance with { JavaExecutable = java },
            ct).ConfigureAwait(false);
    }

    /// <summary>Records the client build and display version one instance now points at. A null
    /// value keeps the existing field, because a source that publishes no build must not erase a
    /// known one.</summary>
    public Task<HytaleInstance> UpdateInstanceClientAsync(
        string id,
        int? build,
        string? versionName,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return UpdateInstanceEntityAsync(
            id,
            current => current with
            {
                Build = build is { } number
                    ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : current.Build,
                VersionName = string.IsNullOrWhiteSpace(versionName)
                    ? current.VersionName
                    : versionName.Trim(),
            },
            ct);
    }

    /// <summary>Adds one offline profile and optionally selects it.</summary>
    public async Task<HytaleProfile> AddProfileAsync(
        string name,
        string? uuid,
        bool select,
        CancellationToken ct = default)
    {
        var clean = HytaleNames.Profile(name);
        var identity = string.IsNullOrWhiteSpace(uuid)
            ? HytaleIds.NewUuid()
            : HytaleNames.Uuid(uuid);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (read.Profiles.Any(item => string.Equals(
            item.Name, clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HytaleProfileNameConflictException(clean);
        }
        if (read.Profiles.Any(item => string.Equals(
            item.Uuid, identity, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HytaleException($"A Hytale profile with UUID {identity} exists.");
        }

        var id = HytaleIds.Unique(
            HytaleIds.Slug(clean),
            candidate => read.Profiles.Any(item => string.Equals(
                item.Id, candidate, StringComparison.Ordinal)));
        var profile = new HytaleProfile(id, clean, identity, DateTimeOffset.UtcNow);
        var added = await _atomic.TryAddAsync(
            ProfileEntity(id),
            new HytaleProfileState(CurrentSchema, profile),
            ct).ConfigureAwait(false);
        if (!added.Written)
        {
            throw added.Status == StoreWriteStatus.TypeMismatch
                ? new HytaleException(
                    $"The Hytale profile address for '{id}' is occupied by another type.")
                : new HytaleException($"A Hytale profile with id '{id}' exists.");
        }

        try
        {
            await UpdateIndexAsync(
                index => index with
                {
                    ProfileOrder = AppendOrder(index.ProfileOrder, id),
                    SelectedProfileId = select
                        ? id
                        : index.SelectedProfileId,
                },
                ct).ConfigureAwait(false);
        }
        catch
        {
            await _store.DeleteAsync<HytaleProfileState>(ProfileEntity(id), ct)
                .ConfigureAwait(false);
            throw;
        }

        return profile;
    }

    /// <summary>Selects a profile by id or unique display name.</summary>
    public async Task<HytaleProfile> SelectProfileAsync(
        string idOrName,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveProfile(read, idOrName);
        await UpdateIndexAsync(
            index => index with { SelectedProfileId = found.Id },
            ct).ConfigureAwait(false);
        return found;
    }

    /// <summary>Removes one profile record.</summary>
    public async Task<bool> RemoveProfileAsync(
        string idOrName,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveProfile(read, idOrName);
        var remaining = read.Profiles
            .Where(item => !string.Equals(item.Id, found.Id, StringComparison.Ordinal))
            .Select(item => item.Id)
            .ToArray();
        await _store.DeleteAsync<HytaleProfileState>(ProfileEntity(found.Id), ct)
            .ConfigureAwait(false);
        await UpdateIndexAsync(
            index => index with
            {
                ProfileOrder = remaining,
                SelectedProfileId = string.Equals(
                    index.SelectedProfileId, found.Id, StringComparison.Ordinal)
                    ? remaining.Length == 1 ? remaining[0] : null
                    : index.SelectedProfileId,
            },
            ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Adds elapsed play time and the last-played timestamp for one instance. The
    /// instance row is updated in one store transaction, so two sessions cannot drop each other's
    /// seconds and unrelated instances are not rewritten.</summary>
    public Task<HytaleInstance> RecordPlayAsync(
        string instanceId,
        TimeSpan elapsed,
        CancellationToken ct = default)
    {
        var seconds = Math.Max(0, (long)elapsed.TotalSeconds);
        var now = DateTimeOffset.UtcNow;
        return UpdateInstanceEntityAsync(
            instanceId,
            current => current with
            {
                PlayedSeconds = current.PlayedSeconds + seconds,
                LastPlayed = now,
            },
            ct);
    }

    /// <summary>Resolves an id first, then a unique display name.</summary>
    public static HytaleInstance ResolveInstance(
        HytaleStateDocument document,
        string? idOrName)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return document.Instances.FirstOrDefault(item => string.Equals(
                item.Id, document.SelectedInstanceId, StringComparison.Ordinal))
                ?? (document.Instances.Count == 1
                    ? document.Instances[0]
                    : throw new HytaleException(
                        document.Instances.Count == 0
                            ? "No Hytale instance is registered. Run: rl hytale setup --name NAME"
                            : "No Hytale instance is selected. Run: rl hytale instance use NAME"));
        }

        var reference = idOrName.Trim();
        var byId = document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, reference, StringComparison.Ordinal));
        if (byId is not null)
            return byId;
        var byName = document.Instances.Where(item => string.Equals(
            item.Name, reference, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byName.Length switch
        {
            1 => byName[0],
            0 => throw new HytaleInstanceNotFoundException(reference),
            _ => throw new HytaleInstanceAmbiguousException(
                reference, byName.Select(item => item.Id).ToArray()),
        };
    }

    /// <summary>Resolves a profile id first, then a unique display name.</summary>
    public static HytaleProfile ResolveProfile(
        HytaleStateDocument document,
        string? idOrName)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return document.Profiles.FirstOrDefault(item => string.Equals(
                item.Id, document.SelectedProfileId, StringComparison.Ordinal))
                ?? (document.Profiles.Count == 1
                    ? document.Profiles[0]
                    : throw new HytaleException(
                        document.Profiles.Count == 0
                            ? "No Hytale offline profile exists. Run: rl hytale profile create NAME"
                            : "No Hytale offline profile is selected. Run: rl hytale profile use NAME"));
        }

        var reference = idOrName.Trim();
        var byId = document.Profiles.FirstOrDefault(item => string.Equals(
            item.Id, reference, StringComparison.Ordinal));
        if (byId is not null)
            return byId;
        var byName = document.Profiles.Where(item => string.Equals(
            item.Name, reference, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byName.Length switch
        {
            1 => byName[0],
            0 => throw new HytaleProfileNotFoundException(reference),
            _ => throw new HytaleProfileAmbiguousException(
                reference, byName.Select(item => item.Id).ToArray()),
        };
    }

    private async Task<HytaleStateDocument> ReadCoreAsync(CancellationToken ct)
    {
        var index = await _store.GetAsync<HytaleStateIndex>(IndexEntity, ct)
            .ConfigureAwait(false);
        if (index is not null)
        {
            var read = await ComposeAsync(index, ct).ConfigureAwait(false);
            if (index.SchemaVersion < CurrentSchema)
            {
                await UpdateIndexAsync(
                    current => current.SchemaVersion >= CurrentSchema
                        ? current
                        : BuildIndex(
                            CurrentSchema,
                            current.SelectedInstanceId,
                            current.SelectedProfileId,
                            current.InstanceOrder ?? [],
                            current.ProfileOrder ?? [],
                            read.Instances),
                    ct).ConfigureAwait(false);
            }

            return read;
        }

        var legacy = await TryImportLegacyAsync(ct).ConfigureAwait(false);
        if (legacy is not null)
        {
            await MigrateAsync(legacy, ct).ConfigureAwait(false);
            await _store.DeleteAsync<HytaleStateDocument>(LegacyStateEntity, ct)
                .ConfigureAwait(false);
            return legacy;
        }

        return new HytaleStateDocument(CurrentSchema, null, null, [], []);
    }

    private async Task<HytaleStateDocument?> TryImportLegacyAsync(CancellationToken ct)
    {
        var stored = await _store.GetAsync<HytaleStateDocument>(LegacyStateEntity, ct)
            .ConfigureAwait(false);
        if (stored is not null)
            return NormalizeDocument(stored);

        if (!File.Exists(_statePath))
            return null;

        var legacy = await ReadLegacyAsync(ct).ConfigureAwait(false);
        var added = await _atomic.TryAddAsync(LegacyStateEntity, legacy, ct)
            .ConfigureAwait(false);
        if (added.Written)
        {
            MoveLegacyFile();
            return NormalizeDocument(legacy);
        }

        if (added.Status == StoreWriteStatus.TypeMismatch)
        {
            throw new HytaleException(
                $"Hytale's old state file '{_statePath}' could not be imported: the launcher "
                + "store address is occupied by another type. The file was left in place.");
        }

        stored = await _store.GetAsync<HytaleStateDocument>(LegacyStateEntity, ct)
            .ConfigureAwait(false);
        if (stored is null)
        {
            throw new HytaleException(
                $"Hytale's old state file '{_statePath}' could not be imported "
                + $"({added.Status}): the launcher store holds no Hytale state document. "
                + "The file was left in place.");
        }

        var kept = NormalizeDocument(stored);
        if (!SameDocument(kept, NormalizeDocument(legacy)))
        {
            throw new HytaleException(
                $"Hytale's old state file '{_statePath}' was not imported: the launcher store "
                + "already holds a different Hytale state. The file was left in place.");
        }

        MoveLegacyFile();
        return kept;
    }

    private async Task MigrateAsync(HytaleStateDocument document, CancellationToken ct)
    {
        foreach (var instance in document.Instances)
        {
            await _store.SetAsync(
                InstanceEntity(instance.Id),
                new HytaleInstanceState(CurrentSchema, instance),
                ct).ConfigureAwait(false);
        }

        foreach (var profile in document.Profiles)
        {
            await _store.SetAsync(
                ProfileEntity(profile.Id),
                new HytaleProfileState(CurrentSchema, profile),
                ct).ConfigureAwait(false);
        }

        await _store.SetAsync(
            IndexEntity,
            BuildIndex(
                CurrentSchema,
                document.SelectedInstanceId,
                document.SelectedProfileId,
                document.Instances.Select(instance => instance.Id).ToArray(),
                document.Profiles.Select(profile => profile.Id).ToArray(),
                document.Instances),
            ct).ConfigureAwait(false);
    }

    private async Task<HytaleStateDocument> ComposeAsync(
        HytaleStateIndex rawIndex,
        CancellationToken ct)
    {
        var index = NormalizeIndex(rawIndex);
        var instances = new Dictionary<string, HytaleInstance>(StringComparer.Ordinal);
        await foreach (var (_, entity) in _store.QueryAsync<HytaleInstanceState>(ct)
            .ConfigureAwait(false))
        {
            var instance = NormalizeEntity(entity);
            instances.TryAdd(instance.Id, instance);
        }

        var profiles = new Dictionary<string, HytaleProfile>(StringComparer.Ordinal);
        await foreach (var (_, entity) in _store.QueryAsync<HytaleProfileState>(ct)
            .ConfigureAwait(false))
        {
            var profile = NormalizeEntity(entity);
            profiles.TryAdd(profile.Id, profile);
        }

        var orderedInstances = Ordered(
            index.InstanceOrder,
            instances,
            instance => instance.Id);
        var orderedProfiles = Ordered(
            index.ProfileOrder,
            profiles,
            profile => profile.Id);
        var selectedInstance = index.SelectedInstanceId;
        if (!instances.ContainsKey(selectedInstance ?? string.Empty))
            selectedInstance = orderedInstances.Count == 1 ? orderedInstances[0].Id : null;
        var selectedProfile = index.SelectedProfileId;
        if (!profiles.ContainsKey(selectedProfile ?? string.Empty))
            selectedProfile = orderedProfiles.Count == 1 ? orderedProfiles[0].Id : null;

        return new HytaleStateDocument(
            CurrentSchema,
            selectedInstance,
            selectedProfile,
            orderedInstances,
            orderedProfiles);
    }

    private static IReadOnlyList<T> Ordered<T>(
        IReadOnlyList<string>? order,
        IReadOnlyDictionary<string, T> values,
        Func<T, string> id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<T>(values.Count);
        foreach (var key in order ?? [])
        {
            if (!seen.Add(key) || !values.TryGetValue(key, out var value))
                continue;
            result.Add(value);
        }

        foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (seen.Add(pair.Key))
                result.Add(pair.Value);
        }

        return result;
    }

    private async Task<HytaleInstance> UpdateInstanceAsync(
        string id,
        Func<HytaleInstance, HytaleInstance> change,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(change);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (!read.Instances.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new HytaleInstanceNotFoundException(id);
        return await UpdateInstanceEntityAsync(id, change, ct).ConfigureAwait(false);
    }

    private async Task<HytaleInstance> UpdateInstanceEntityAsync(
        string id,
        Func<HytaleInstance, HytaleInstance> change,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(change);
        Func<HytaleInstanceState, HytaleInstanceState> update = entity =>
        {
            var current = NormalizeEntity(entity);
            var next = change(current);
            ArgumentNullException.ThrowIfNull(next);
            return new HytaleInstanceState(CurrentSchema, next);
        };
        var write = await _atomic.UpdateAsync(InstanceEntity(id), update, ct)
            .ConfigureAwait(false);
        return write.Status switch
        {
            StoreWriteStatus.Written => write.Value!.Value,
            StoreWriteStatus.Missing => throw new HytaleInstanceNotFoundException(id),
            _ => throw new HytaleException(
                $"Hytale instance '{id}' could not be updated in the launcher store."),
        };
    }

    private async Task<HytaleStateIndex> UpdateIndexAsync(
        Func<HytaleStateIndex, HytaleStateIndex> change,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(change);
        var write = await _atomic.UpdateAsync(IndexEntity, change, ct).ConfigureAwait(false);
        if (write.Written)
            return write.Value!;

        if (write.Status != StoreWriteStatus.Missing)
        {
            throw new HytaleException(
                "Hytale state could not be updated in the launcher store.");
        }

        var created = change(EmptyIndex());
        var added = await _atomic.TryAddAsync(IndexEntity, created, ct).ConfigureAwait(false);
        if (added.Written)
            return added.Value!;

        write = await _atomic.UpdateAsync(IndexEntity, change, ct).ConfigureAwait(false);
        if (write.Written)
            return write.Value!;
        throw new HytaleException("Hytale state could not be updated in the launcher store.");
    }

    private void MoveLegacyFile()
    {
        if (!File.Exists(_statePath))
            return;
        try
        {
            File.Move(_statePath, BackupPath, overwrite: true);
        }
        catch (FileNotFoundException)
        {
            // Another process completed the same import and already moved the file.
        }
        catch (IOException exception)
        {
            if (!File.Exists(BackupPath))
            {
                throw new HytaleException(
                    $"Hytale's old state file '{_statePath}' was imported but could not be moved "
                    + $"to '{BackupPath}'; move it aside by hand to finish the migration.",
                    exception);
            }
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new HytaleException(
                $"Hytale's old state file '{_statePath}' was imported but cannot be moved to "
                + $"'{BackupPath}'; move it aside by hand to finish the migration.",
                exception);
        }
    }

    private async Task<HytaleStateDocument> ReadLegacyAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(_statePath);
            var document = await JsonSerializer.DeserializeAsync<HytaleStateDocument>(
                stream, LegacyOptions, ct).ConfigureAwait(false);
            if (document is null)
                throw new HytaleException($"Hytale state '{_statePath}' is empty.");
            return NormalizeDocument(document);
        }
        catch (JsonException exception)
        {
            throw new HytaleException(
                $"Hytale state '{_statePath}' is not valid JSON: {exception.Message}. Move the file "
                + "aside to start fresh.",
                exception);
        }
    }

    private static HytaleStateIndex NormalizeIndex(HytaleStateIndex index)
    {
        if (index.SchemaVersion is not (PreviousSchema or CurrentSchema))
        {
            throw new HytaleException(
                $"Hytale state uses schema {index.SchemaVersion}; this launcher understands "
                + $"schema {PreviousSchema} or {CurrentSchema}. Move the stored state aside to "
                + "start fresh.");
        }

        return index with
        {
            InstanceOrder = index.InstanceOrder ?? [],
            ProfileOrder = index.ProfileOrder ?? [],
            InstanceNames = CopyNames(index.InstanceNames),
            InstanceDirectories = CopyDirectories(index.InstanceDirectories),
        };
    }

    private static HytaleInstance NormalizeEntity(HytaleInstanceState entity)
    {
        if (entity.SchemaVersion is not (LegacySchema or PreviousSchema or CurrentSchema))
        {
            throw new HytaleException(
                $"Hytale instance state uses schema {entity.SchemaVersion}; this launcher "
                + $"understands schema {LegacySchema}, {PreviousSchema} or {CurrentSchema}.");
        }

        return entity.Value
            ?? throw new HytaleException("Hytale instance state is missing its instance value.");
    }

    private static HytaleProfile NormalizeEntity(HytaleProfileState entity)
    {
        if (entity.SchemaVersion is not (LegacySchema or PreviousSchema or CurrentSchema))
        {
            throw new HytaleException(
                $"Hytale profile state uses schema {entity.SchemaVersion}; this launcher "
                + $"understands schema {LegacySchema}, {PreviousSchema} or {CurrentSchema}.");
        }

        return entity.Value
            ?? throw new HytaleException("Hytale profile state is missing its profile value.");
    }

    private static HytaleStateDocument NormalizeDocument(HytaleStateDocument document)
    {
        if (document.SchemaVersion is not (LegacySchema or PreviousSchema or CurrentSchema))
        {
            throw new HytaleException(
                $"Hytale state uses schema {document.SchemaVersion}; this launcher understands "
                + $"schema {LegacySchema}, {PreviousSchema} or {CurrentSchema}. Move the stored "
                + "state aside to start fresh.");
        }

        if (document.Instances is null)
        {
            throw new HytaleException(
                "Hytale state is incomplete: the 'instances' array is missing. A document must "
                + "declare an explicit array; move the file aside to start fresh.");
        }

        if (document.Profiles is null)
        {
            throw new HytaleException(
                "Hytale state is incomplete: the 'profiles' array is missing. A document must "
                + "declare an explicit array; move the file aside to start fresh.");
        }

        var instances = document.Instances
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var profiles = document.Profiles
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
        var selectedInstance = document.SelectedInstanceId;
        if (!instances.Any(item => string.Equals(item.Id, selectedInstance, StringComparison.Ordinal)))
            selectedInstance = instances.Length == 1 ? instances[0].Id : null;
        var selectedProfile = document.SelectedProfileId;
        if (!profiles.Any(item => string.Equals(item.Id, selectedProfile, StringComparison.Ordinal)))
            selectedProfile = profiles.Length == 1 ? profiles[0].Id : null;
        return new HytaleStateDocument(
            CurrentSchema,
            selectedInstance,
            selectedProfile,
            instances,
            profiles);
    }

    private static bool SameDocument(HytaleStateDocument left, HytaleStateDocument right)
    {
        return left.SchemaVersion == right.SchemaVersion
            && string.Equals(
                left.SelectedInstanceId, right.SelectedInstanceId, StringComparison.Ordinal)
            && string.Equals(
                left.SelectedProfileId, right.SelectedProfileId, StringComparison.Ordinal)
            && left.Instances.SequenceEqual(right.Instances)
            && left.Profiles.SequenceEqual(right.Profiles);
    }

    private static HytaleStateIndex EmptyIndex() =>
        new(CurrentSchema, null, null, [], [], CopyNames(null), CopyDirectories(null));

    private static HytaleStateIndex BuildIndex(
        int schema,
        string? selectedInstanceId,
        string? selectedProfileId,
        IReadOnlyList<string> instanceOrder,
        IReadOnlyList<string> profileOrder,
        IReadOnlyList<HytaleInstance> instances)
    {
        var names = CopyNames(null);
        var directories = CopyDirectories(null);
        foreach (var instance in instances)
        {
            names.TryAdd(NormalizeNameKey(instance.Name), instance.Id);
            if (instance.GameDirectory is { Length: > 0 } directory)
                directories.TryAdd(directory, instance.Id);
        }

        return new HytaleStateIndex(
            schema,
            selectedInstanceId,
            selectedProfileId,
            instanceOrder,
            profileOrder,
            names,
            directories);
    }

    private static HytaleStateIndex AddInstanceToIndex(
        HytaleStateIndex index,
        HytaleInstance instance,
        bool select)
    {
        var names = CopyNames(index.InstanceNames);
        if (names.TryGetValue(instance.Name, out var owner)
            && !string.Equals(owner, instance.Id, StringComparison.Ordinal))
        {
            throw new HytaleInstanceNameConflictException(instance.Name);
        }

        var directories = CopyDirectories(index.InstanceDirectories);
        if (instance.GameDirectory is { Length: > 0 } directory
            && directories.TryGetValue(directory, out var directoryOwner)
            && !string.Equals(directoryOwner, instance.Id, StringComparison.Ordinal))
        {
            throw new HytaleException(
                $"The game directory '{directory}' is already registered.");
        }

        names[NormalizeNameKey(instance.Name)] = instance.Id;
        if (instance.GameDirectory is { Length: > 0 } gameDirectory)
            directories[gameDirectory] = instance.Id;
        return index with
        {
            InstanceOrder = AppendOrder(index.InstanceOrder, instance.Id),
            SelectedInstanceId = select ? instance.Id : index.SelectedInstanceId,
            InstanceNames = names,
            InstanceDirectories = directories,
        };
    }

    private static HytaleStateIndex RenameInstanceInIndex(
        HytaleStateIndex index,
        HytaleInstance current,
        string name)
    {
        var names = CopyNames(index.InstanceNames);
        if (names.TryGetValue(name, out var owner)
            && !string.Equals(owner, current.Id, StringComparison.Ordinal))
        {
            throw new HytaleInstanceNameConflictException(name);
        }

        if (names.TryGetValue(current.Name, out var oldOwner)
            && string.Equals(oldOwner, current.Id, StringComparison.Ordinal))
        {
            names.Remove(NormalizeNameKey(current.Name));
        }

        names[NormalizeNameKey(name)] = current.Id;
        return index with { InstanceNames = names };
    }

    private static HytaleStateIndex RemoveInstanceFromIndex(
        HytaleStateIndex index,
        HytaleInstance found,
        IReadOnlyList<string> remaining)
    {
        var names = CopyNames(index.InstanceNames);
        if (names.TryGetValue(found.Name, out var nameOwner)
            && string.Equals(nameOwner, found.Id, StringComparison.Ordinal))
        {
            names.Remove(NormalizeNameKey(found.Name));
        }

        var directories = CopyDirectories(index.InstanceDirectories);
        if (found.GameDirectory is { Length: > 0 } directory
            && directories.TryGetValue(directory, out var directoryOwner)
            && string.Equals(directoryOwner, found.Id, StringComparison.Ordinal))
        {
            directories.Remove(directory);
        }
        return index with
        {
            InstanceOrder = remaining,
            SelectedInstanceId = string.Equals(
                index.SelectedInstanceId, found.Id, StringComparison.Ordinal)
                ? remaining.Count == 1 ? remaining[0] : null
                : index.SelectedInstanceId,
            InstanceNames = names,
            InstanceDirectories = directories,
        };
    }

    private static Dictionary<string, string> CopyNames(
        IReadOnlyDictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source is null)
            return copy;
        foreach (var pair in source)
            copy[pair.Key] = pair.Value;
        return copy;
    }

    private static Dictionary<string, string> CopyDirectories(
        IReadOnlyDictionary<string, string>? source)
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is null)
            return copy;
        foreach (var pair in source)
            copy[pair.Key] = pair.Value;
        return copy;
    }

    private static string NormalizeNameKey(string name) => name.Trim();

    private static EntityRef InstanceEntity(string id) => new(InstanceStoreKind, id);

    private static EntityRef ProfileEntity(string id) => new(ProfileStoreKind, id);

    private static IReadOnlyList<string> AppendOrder(
        IReadOnlyList<string>? order,
        string id)
    {
        var result = (order ?? [])
            .Where(item => !string.Equals(item, id, StringComparison.Ordinal))
            .ToList();
        result.Add(id);
        return result;
    }

    private static string CleanInstanceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new HytaleException("A Hytale instance needs a name.");
        var trimmed = name.Trim();
        if (trimmed.Length > 64 || trimmed.Any(char.IsControl))
            throw new HytaleException("A Hytale instance name must be 1-64 printable characters.");
        return trimmed;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string CleanEnvironmentName(string? name)
    {
        var clean = name?.Trim() ?? string.Empty;
        if (clean.Length == 0 || clean.Length > 128
            || !(char.IsAsciiLetter(clean[0]) || clean[0] == '_')
            || clean.Any(character =>
                !(char.IsAsciiLetterOrDigit(character) || character == '_')))
        {
            throw new HytaleException(
                "An environment variable name must be 1-128 ASCII letters, digits or '_' and "
                + "must not start with a digit.");
        }
        return clean;
    }

    private static string CleanEnvironmentValue(string? value)
    {
        var clean = value ?? string.Empty;
        if (clean.Length > 4096 || clean.Any(character => character is '\r' or '\n' or '\0'))
            throw new HytaleException(
                "An environment value must be a single line of at most 4096 characters.");
        return clean;
    }

    private static string? CleanNotes(string? notes)
    {
        var trimmed = notes?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length > 512 ? trimmed[..512] : trimmed;
    }

    private void DeleteOwnedUserData(HytaleInstance instance)
    {
        if (!instance.OwnsUserData)
        {
            throw new HytaleException(
                $"Instance '{instance.Name}' uses user data it does not own at "
                + $"'{instance.UserDataDirectory}'; the launcher will not delete it.");
        }

        var userData = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(instance.UserDataDirectory));
        var ownedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstancesRoot))
            + Path.DirectorySeparatorChar;
        if (!userData.StartsWith(ownedRoot, PathComparison))
        {
            throw new HytaleException(
                $"Refusing to delete '{userData}': it is outside the launcher-owned instance root.");
        }

        if (Directory.Exists(userData))
            Directory.Delete(userData, recursive: true);
    }

    /// <summary>Deletes a copied game tree that lives inside the launcher-owned instance root.
    /// A tree borrowed from an official or another launcher is left untouched.</summary>
    private void DeleteOwnedGameTree(HytaleInstance instance)
    {
        var game = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(instance.GameDirectory));
        var ownedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstancesRoot));
        var ownedPrefix = ownedRoot + Path.DirectorySeparatorChar;
        if (!game.StartsWith(ownedPrefix, PathComparison))
            return;

        if (Directory.Exists(game))
            Directory.Delete(game, recursive: true);
    }
}

/// <summary>One persisted instance row. The wrapper keeps a per-row schema for future field
/// migrations without changing the public <see cref="HytaleInstance"/> record.</summary>
internal sealed record HytaleInstanceState(int SchemaVersion, HytaleInstance Value);

/// <summary>One persisted offline profile row.</summary>
internal sealed record HytaleProfileState(int SchemaVersion, HytaleProfile Value);

/// <summary>The small document that only owns cross-instance selection and display order.</summary>
internal sealed record HytaleStateIndex(
    int SchemaVersion,
    string? SelectedInstanceId,
    string? SelectedProfileId,
    IReadOnlyList<string> InstanceOrder,
    IReadOnlyList<string> ProfileOrder,
    IReadOnlyDictionary<string, string>? InstanceNames = null,
    IReadOnlyDictionary<string, string>? InstanceDirectories = null);
