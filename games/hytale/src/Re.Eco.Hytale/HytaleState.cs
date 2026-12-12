using System.Text.Json;
using Re.Abi;

namespace Re.Eco.Hytale;

/// <summary>Reads and writes the module's durable state through the launcher's typed store. The
/// whole document lives under one stable entity and every mutation is an atomic read-modify-write,
/// so two command processes cannot lose each other's instances, profiles or selection. An old
/// `state.json` is imported once, kept beside the store as `state.json.bak`, and never written
/// again.</summary>
public sealed class HytaleState
{
    /// <summary>The stable kind the Hytale state document lives under.</summary>
    internal const string StoreKind = "hytale.state";

    private const int CurrentSchema = 1;

    private static readonly EntityRef StateEntity = new(StoreKind, "root");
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

    /// <summary>Reads the current state, importing a legacy state file on first use.</summary>
    public async Task<HytaleStateDocument> ReadAsync(CancellationToken ct = default)
    {
        return await ReadCoreAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Adds one instance and optionally selects it.</summary>
    public async Task<HytaleInstance> AddInstanceAsync(
        HytaleInstance instance,
        bool select,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        await MutateAsync(
            document =>
            {
                if (document.Instances.Any(item => string.Equals(
                    item.Id, instance.Id, StringComparison.Ordinal)))
                {
                    throw new HytaleException($"An instance with id '{instance.Id}' exists.");
                }
                if (document.Instances.Any(item => string.Equals(
                    item.Name, instance.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new HytaleInstanceNameConflictException(instance.Name);
                }
                if (document.Instances.Any(item => string.Equals(
                    item.GameDirectory, instance.GameDirectory, StringComparison.Ordinal)))
                {
                    throw new HytaleException(
                        $"The game directory '{instance.GameDirectory}' is already registered.");
                }

                return document with
                {
                    Instances = document.Instances.Append(instance).ToArray(),
                    SelectedInstanceId = select
                        ? instance.Id
                        : document.SelectedInstanceId,
                };
            },
            read,
            ct).ConfigureAwait(false);
        return instance;
    }

    /// <summary>Selects an instance by id or unique display name.</summary>
    public async Task<HytaleInstance> SelectInstanceAsync(
        string idOrName,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveInstance(read, idOrName);
        await MutateAsync(
            document =>
            {
                var current = ResolveInstance(document, idOrName);
                return document with { SelectedInstanceId = current.Id };
            },
            read,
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

        await MutateAsync(
            document =>
            {
                var current = ResolveInstance(document, found.Id);
                var remaining = document.Instances
                    .Where(item => !string.Equals(item.Id, current.Id, StringComparison.Ordinal))
                    .ToArray();
                var selected = document.SelectedInstanceId;
                if (string.Equals(selected, current.Id, StringComparison.Ordinal))
                    selected = remaining.Length == 1 ? remaining[0].Id : null;
                return document with
                {
                    Instances = remaining,
                    SelectedInstanceId = selected,
                };
            },
            read,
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
        if (!read.Instances.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new HytaleInstanceNotFoundException(id);

        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = document.Instances.FirstOrDefault(item => string.Equals(
                    item.Id, id, StringComparison.Ordinal))
                    ?? throw new HytaleInstanceNotFoundException(id);
                if (document.Instances.Any(item =>
                    !string.Equals(item.Id, current.Id, StringComparison.Ordinal)
                    && string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new HytaleInstanceNameConflictException(clean);
                }

                var next = current with { Name = clean };
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(
                            item.Id, next.Id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
    }

    /// <summary>Sets or clears one instance's free-form notes. Null or blank clears them.</summary>
    public async Task<HytaleInstance> SetInstanceNotesAsync(
        string id,
        string? notes,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var clean = CleanNotes(notes);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (!read.Instances.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new HytaleInstanceNotFoundException(id);

        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = document.Instances.First(item => string.Equals(
                    item.Id, id, StringComparison.Ordinal));
                var next = current with { Notes = clean };
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(
                            item.Id, next.Id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
    }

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

    /// <summary>Moves one instance to a zero-based position in the durable list. The list order is
    /// the display order a surface reads; no numeric rank is stored twice.</summary>
    public async Task<IReadOnlyList<HytaleInstance>> ReorderInstanceAsync(
        string id,
        int position,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (!read.Instances.Any(item => string.Equals(item.Id, id, StringComparison.Ordinal)))
            throw new HytaleInstanceNotFoundException(id);

        HytaleInstance[] ordered = [];
        await MutateAsync(
            document =>
            {
                var list = document.Instances.ToList();
                var current = list.FirstOrDefault(item => string.Equals(
                    item.Id, id, StringComparison.Ordinal))
                    ?? throw new HytaleInstanceNotFoundException(id);
                list.Remove(current);
                var target = Math.Clamp(position, 0, list.Count);
                list.Insert(target, current);
                ordered = [.. list];
                return document with { Instances = ordered };
            },
            read,
            ct).ConfigureAwait(false);
        return ordered;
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

        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = document.Instances.First(item => string.Equals(
                    item.Id, id, StringComparison.Ordinal));
                var next = change(current);
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(item.Id, id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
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
        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = ResolveInstance(document, found.Id);
                var next = current with { JavaExecutable = java };
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(
                            item.Id, next.Id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
    }

    /// <summary>Records the client build and display version one instance now points at. A null
    /// value keeps the existing field, because a source that publishes no build must not erase a
    /// known one.</summary>
    public async Task<HytaleInstance> UpdateInstanceClientAsync(
        string id,
        int? build,
        string? versionName,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = read.Instances.FirstOrDefault(item => string.Equals(
            item.Id, id, StringComparison.Ordinal))
            ?? throw new HytaleInstanceNotFoundException(id);
        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = document.Instances.First(item => string.Equals(
                    item.Id, id, StringComparison.Ordinal));
                var next = current with
                {
                    Build = build is { } number
                        ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : current.Build,
                    VersionName = string.IsNullOrWhiteSpace(versionName)
                        ? current.VersionName
                        : versionName.Trim(),
                };
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(item.Id, id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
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
        HytaleProfile? created = null;
        await MutateAsync(
            document =>
            {
                if (document.Profiles.Any(item => string.Equals(
                    item.Name, clean, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new HytaleProfileNameConflictException(clean);
                }
                if (document.Profiles.Any(item => string.Equals(
                    item.Uuid, identity, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new HytaleException(
                        $"A Hytale profile with UUID {identity} exists.");
                }

                var id = HytaleIds.Unique(
                    HytaleIds.Slug(clean),
                    candidate => document.Profiles.Any(item => string.Equals(
                        item.Id, candidate, StringComparison.Ordinal)));
                var profile = new HytaleProfile(id, clean, identity, DateTimeOffset.UtcNow);
                created = profile;
                return document with
                {
                    Profiles = document.Profiles.Append(profile).ToArray(),
                    SelectedProfileId = select
                        ? profile.Id
                        : document.SelectedProfileId,
                };
            },
            read,
            ct).ConfigureAwait(false);
        return created!;
    }

    /// <summary>Selects a profile by id or unique display name.</summary>
    public async Task<HytaleProfile> SelectProfileAsync(
        string idOrName,
        CancellationToken ct = default)
    {
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = ResolveProfile(read, idOrName);
        await MutateAsync(
            document =>
            {
                var current = ResolveProfile(document, idOrName);
                return document with { SelectedProfileId = current.Id };
            },
            read,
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
        await MutateAsync(
            document =>
            {
                var current = ResolveProfile(document, found.Id);
                var remaining = document.Profiles
                    .Where(item => !string.Equals(item.Id, current.Id, StringComparison.Ordinal))
                    .ToArray();
                var selected = document.SelectedProfileId;
                if (string.Equals(selected, current.Id, StringComparison.Ordinal))
                    selected = remaining.Length == 1 ? remaining[0].Id : null;
                return document with
                {
                    Profiles = remaining,
                    SelectedProfileId = selected,
                };
            },
            read,
            ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Adds elapsed play time and the last-played timestamp for one instance. The read and
    /// the write are one store transaction, so two sessions cannot drop each other's seconds.</summary>
    public async Task<HytaleInstance> RecordPlayAsync(
        string instanceId,
        TimeSpan elapsed,
        CancellationToken ct = default)
    {
        var seconds = Math.Max(0, (long)elapsed.TotalSeconds);
        var now = DateTimeOffset.UtcNow;
        var read = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (!read.Instances.Any(item => string.Equals(
            item.Id, instanceId, StringComparison.Ordinal)))
        {
            throw new HytaleInstanceNotFoundException(instanceId);
        }

        HytaleInstance? updated = null;
        await MutateAsync(
            document =>
            {
                var current = document.Instances.FirstOrDefault(item => string.Equals(
                    item.Id, instanceId, StringComparison.Ordinal))
                    ?? throw new HytaleInstanceNotFoundException(instanceId);
                var next = current with
                {
                    PlayedSeconds = current.PlayedSeconds + seconds,
                    LastPlayed = now,
                };
                updated = next;
                return document with
                {
                    Instances = document.Instances
                        .Select(item => string.Equals(
                            item.Id, next.Id, StringComparison.Ordinal)
                            ? next
                            : item)
                        .ToArray(),
                };
            },
            read,
            ct).ConfigureAwait(false);
        return updated!;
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
                            : "No Hytale profile is selected. Run: rl hytale profile use NAME"));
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
        var stored = await _store.GetAsync<HytaleStateDocument>(StateEntity, ct)
            .ConfigureAwait(false);
        if (stored is not null)
            return Normalize(stored);

        if (File.Exists(_statePath))
        {
            var legacy = await ReadLegacyAsync(ct).ConfigureAwait(false);
            var added = await _atomic.TryAddAsync(StateEntity, legacy, ct)
                .ConfigureAwait(false);
            if (added.Written)
            {
                MoveLegacyFile();
                return Normalize(legacy);
            }

            if (added.Status == StoreWriteStatus.TypeMismatch)
            {
                throw new HytaleException(
                    $"Hytale's old state file '{_statePath}' could not be imported: the launcher "
                    + "store address is occupied by another type. The file was left in place.");
            }

            stored = await _store.GetAsync<HytaleStateDocument>(StateEntity, ct)
                .ConfigureAwait(false);
            if (stored is null)
            {
                throw new HytaleException(
                    $"Hytale's old state file '{_statePath}' could not be imported "
                    + $"({added.Status}): the launcher store holds no Hytale state document. "
                    + "The file was left in place.");
            }

            var kept = Normalize(stored);
            if (!SameDocument(kept, legacy))
            {
                throw new HytaleException(
                    $"Hytale's old state file '{_statePath}' was not imported: the launcher store "
                    + "already holds a different Hytale state. The file was left in place.");
            }

            MoveLegacyFile();
            return kept;
        }

        return Normalize(stored
            ?? new HytaleStateDocument(CurrentSchema, null, null, [], []));
    }

    private async Task MutateAsync(
        Func<HytaleStateDocument, HytaleStateDocument> mutate,
        HytaleStateDocument read,
        CancellationToken ct)
    {
        await _atomic.TryAddAsync(StateEntity, read, ct).ConfigureAwait(false);
        var write = await _atomic.UpdateAsync(StateEntity, mutate, ct).ConfigureAwait(false);
        if (!write.Written)
        {
            throw new HytaleException(
                "Hytale state could not be updated in the launcher store.");
        }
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
            if (document.SchemaVersion != CurrentSchema)
            {
                throw new HytaleException(
                    $"Hytale state '{_statePath}' uses schema {document.SchemaVersion}; this "
                    + $"launcher understands schema {CurrentSchema}. Move the file aside to start "
                    + "fresh.");
            }

            return Normalize(document);
        }
        catch (JsonException exception)
        {
            throw new HytaleException(
                $"Hytale state '{_statePath}' is not valid JSON: {exception.Message}. Move the file "
                + "aside to start fresh.",
                exception);
        }
    }

    private static HytaleStateDocument Normalize(HytaleStateDocument document)
    {
        if (document.SchemaVersion != CurrentSchema)
        {
            throw new HytaleException(
                $"Hytale state uses schema {document.SchemaVersion}; this launcher understands "
                + $"schema {CurrentSchema}. Move the stored state aside to start fresh.");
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

        var instances = document.Instances;
        var profiles = document.Profiles;
        var selectedInstance = document.SelectedInstanceId;
        if (!instances.Any(item => string.Equals(item.Id, selectedInstance, StringComparison.Ordinal)))
            selectedInstance = instances.Count == 1 ? instances[0].Id : null;
        var selectedProfile = document.SelectedProfileId;
        if (!profiles.Any(item => string.Equals(item.Id, selectedProfile, StringComparison.Ordinal)))
            selectedProfile = profiles.Count == 1 ? profiles[0].Id : null;
        return document with
        {
            SchemaVersion = CurrentSchema,
            Instances = instances,
            Profiles = profiles,
            SelectedInstanceId = selectedInstance,
            SelectedProfileId = selectedProfile,
        };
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
