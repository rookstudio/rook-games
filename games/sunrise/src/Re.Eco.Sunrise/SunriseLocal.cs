using System.Text.Json;
using Re.Abi;
using Re.GameKit;

namespace Re.Eco.Sunrise;

/// <summary>Where this launcher keeps Sunrise without Sunrise's launcher: installed builds,
/// prepared resources, game homes, Minecraft caches and the runtime it manages.</summary>
public sealed class SunriseLayout
{
    /// <summary>Creates a layout rooted in the product's durable data folder. When
    /// <paramref name="cacheRoot"/> or <paramref name="runtimeRoot"/> is supplied it replaces the
    /// root-relative default, so rebuildable caches and managed runtimes can live in a separate
    /// storage budget.</summary>
    public SunriseLayout(string root, string? cacheRoot = null, string? runtimeRoot = null)
    {
        Root = Normalize(root, nameof(root));
        Versions = Path.Combine(Root, "versions");
        GameHome = Path.Combine(Root, "game");
        Instances = Path.Combine(Root, "instances");
        Cache = cacheRoot is null
            ? Path.Combine(Root, "cache")
            : Normalize(cacheRoot, nameof(cacheRoot));
        Runtime = runtimeRoot is null
            ? Path.Combine(Root, "runtime")
            : Normalize(runtimeRoot, nameof(runtimeRoot));
    }

    private static string Normalize(string path, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path, paramName);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>The launcher-owned root.</summary>
    public string Root { get; }
    /// <summary>Installed Sunrise builds, one folder per tag.</summary>
    public string Versions { get; }
    /// <summary>The default instance's game home.</summary>
    public string GameHome { get; }
    /// <summary>Additional instance homes.</summary>
    public string Instances { get; }
    /// <summary>Downloaded Minecraft metadata, jars, libraries and assets.</summary>
    public string Cache { get; }
    /// <summary>Managed Java runtimes for preparation.</summary>
    public string Runtime { get; }
}

/// <summary>One local Sunrise instance: a named game folder, never a Sunrise launcher record.</summary>
public sealed record SunriseLocalInstance(
    string Id,
    string Name,
    string Home,
    bool Selected)
{
    /// <summary><c>own</c>, <c>port</c> or <c>pack</c>. Imported content is copied into a local
    /// folder; the source launcher data is never linked or modified.</summary>
    public string Kind { get; init; } = "own";
}

/// <summary>The one durable Sunrise instance document, stored under one stable entity.</summary>
internal sealed record SunriseStateDocument(
    int Schema,
    IReadOnlyList<SunriseLocalInstance> Instances);

/// <summary>Reads and writes the local instance list through the launcher's typed store. The whole
/// document lives under one stable entity and every mutation is an atomic read-modify-write, so
/// two command processes cannot lose each other's instances or selection. An old
/// <c>instances.json</c> is imported once, kept beside the store as <c>instances.json.bak</c>, and
/// never written again.</summary>
public sealed class SunriseState
{
    /// <summary>The stable kind the Sunrise instance document lives under.</summary>
    internal const string StoreKind = "sunrise.state";

    private const int CurrentSchema = 1;

    private static readonly EntityRef StateEntity = new(StoreKind, "root");
    private static readonly JsonSerializerOptions LegacyOptions = new(JsonSerializerDefaults.Web);

    private readonly Func<IStore> _store;
    private readonly SunriseLayout _layout;
    private readonly IImportStaging? _staging;
    private readonly string _path;

    /// <summary>Creates the state over one atomic store and the launcher's Sunrise layout.</summary>
    public SunriseState(IStore store, SunriseLayout layout, IImportStaging? staging = null)
        : this(() => store, layout, staging)
    {
        ArgumentNullException.ThrowIfNull(store);
    }

    /// <summary>Creates the state over a lazily resolved store. The module host supplies the
    /// migration-aware store through <c>IActivationContext.Store</c>, so binding it at activation
    /// time keeps a registration-time raw store from bypassing component migrations.</summary>
    public SunriseState(
        Func<IStore> store,
        SunriseLayout layout,
        IImportStaging? staging = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(layout);
        _store = store;
        _layout = layout;
        _staging = staging;
        _path = Path.Combine(layout.Root, "instances.json");
    }

    private IStore Store => _store();

    private IStoreAtomic Atomic => Store as IStoreAtomic
        ?? throw new InvalidOperationException(
            "Sunrise state needs the launcher's atomic store (IStoreAtomic).");

    /// <summary>The retired instance file, imported once for migration.</summary>
    public string StatePath => _path;

    /// <summary>The preserved copy of the retired instance file, when one was imported.</summary>
    public string BackupPath => _path + ".bak";

    /// <summary>The instance list, creating the default instance when none is stored.</summary>
    public async Task<IReadOnlyList<SunriseLocalInstance>> ListAsync(CancellationToken ct)
    {
        var document = await ReadCoreAsync(ct).ConfigureAwait(false);
        if (document.Instances.Count == 0)
        {
            Directory.CreateDirectory(_layout.GameHome);
            document = await MutateAsync(
                current => current.Instances.Count == 0 ? Default(current) : current,
                document,
                ct).ConfigureAwait(false);
        }

        Directory.CreateDirectory(document.Instances[0].Home);
        return document.Instances;
    }

    /// <summary>The instance list without creating anything: no default home, no legacy-file
    /// move, no directory. A store with no instance still reports the stable default so a
    /// read-only capability can name the folder it would use. Diagnostics, saves and captures use
    /// this, because their contract forbids writes.</summary>
    public async Task<IReadOnlyList<SunriseLocalInstance>> ReadAsync(CancellationToken ct)
    {
        var stored = await Store.GetAsync<SunriseStateDocument>(StateEntity, ct)
            .ConfigureAwait(false);
        SunriseStateDocument document;
        if (stored is not null)
            document = Normalize(stored);
        else if (File.Exists(_path))
            document = await ReadLegacyAsync(ct).ConfigureAwait(false);
        else
            document = new SunriseStateDocument(CurrentSchema, []);

        var instances = document.Instances.Count == 0
            ? Default(document).Instances
            : document.Instances;
        return instances.ToArray();
    }

    /// <summary>Adds a named instance and selects it.</summary>
    public async Task<SunriseLocalInstance> CreateAsync(
        string name,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var clean = name.Trim();
        var document = await ReadCoreAsync(ct).ConfigureAwait(false);
        EnsureUnique(document, clean);
        var id = Slug(clean);
        var home = Path.Combine(_layout.Instances, id);
        Directory.CreateDirectory(home);
        SunriseLocalInstance? created = null;
        try
        {
            await MutateAsync(
                current =>
                {
                    EnsureUnique(current, clean);
                    var instance = new SunriseLocalInstance(id, clean, home, true);
                    created = instance;
                    return current with
                    {
                        Instances = current.Instances
                            .Select(item => item with { Selected = false })
                            .Append(instance)
                            .ToArray(),
                    };
                },
                document,
                ct).ConfigureAwait(false);
        }
        catch
        {
            DeleteEmptyDirectory(home);
            throw;
        }

        return created!;
    }

    /// <summary>Copies a ported/pack game folder into a new local instance. The source is never
    /// linked; conflicts are explicit and a failed copy leaves no record.</summary>
    public async Task<SunriseLocalInstance> ImportAsync(
        string name,
        string source,
        string kind,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (kind is not ("port" or "pack"))
            throw new ArgumentException("Imported instances must be 'port' or 'pack'.", nameof(kind));
        var clean = name.Trim();
        var from = Path.GetFullPath(source);
        if (_staging is null && !Directory.Exists(from))
            throw new InvalidOperationException($"Source folder '{from}' does not exist.");
        if (from.StartsWith(Path.GetFullPath(_layout.Root) + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The import source must live outside the launcher-owned Sunrise root.");

        var id = Slug(clean);
        var home = Path.Combine(_layout.Instances, id);
        var staging = home + ".import-" + Guid.NewGuid().ToString("N");
        var lockPath = home + ".import.lock";
        using var importLock = AcquireImportLock(lockPath, clean);
        try
        {
            var document = await ReadCoreAsync(ct).ConfigureAwait(false);
            EnsureUnique(document, clean);
            if (Directory.Exists(home) && Directory.EnumerateFileSystemEntries(home).Any())
                throw new InvalidOperationException(
                    $"Instance folder '{home}' already contains files; refusing to overwrite it.");

            try
            {
                // Copy into a private staging directory first. The shared home is only claimed
                // after the copy succeeds, and the import lock prevents a second importer from
                // deleting a directory this one just won. Under the guest boundary the host
                // creates that staging directory inside this module's writable root so the module
                // never receives read authority over the user-selected source tree.
                if (_staging is not null)
                {
                    Directory.CreateDirectory(_layout.Instances);
                    var staged = await _staging.StageDirectoryAsync(
                        new ImportStagingRequest(from, _layout.Instances),
                        ct).ConfigureAwait(false);
                    var stagedFull = Path.GetFullPath(staged.Path);
                    var instancesRoot = Path.GetFullPath(_layout.Instances);
                    if (!stagedFull.StartsWith(
                            instancesRoot + Path.DirectorySeparatorChar,
                            StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException(
                            "The host returned an import staging path outside this module's instances root.");
                    }
                    staging = stagedFull;
                }
                else
                {
                    CopyTree(from, staging);
                }

                if (Directory.Exists(home))
                    Directory.Delete(home, recursive: false);
                Directory.Move(staging, home);

                SunriseLocalInstance? created = null;
                await MutateAsync(
                    current =>
                    {
                        EnsureUnique(current, clean);
                        var instance = new SunriseLocalInstance(id, clean, home, true)
                        {
                            Kind = kind,
                        };
                        created = instance;
                        return current with
                        {
                            Instances = current.Instances
                                .Select(item => item with { Selected = false })
                                .Append(instance)
                                .ToArray(),
                        };
                    },
                    document,
                    ct).ConfigureAwait(false);
                return created!;
            }
            catch
            {
                TryDeleteTree(staging);
                TryDeleteTree(home);
                throw;
            }
        }
        finally
        {
            try
            {
                File.Delete(lockPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static FileStream AcquireImportLock(string lockPath, string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
        try
        {
            return new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException(
                $"Another import for '{name}' is already running.", exception);
        }
    }

    private static void TryDeleteTree(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException(
                    $"Source entry '{entry}' is a link; imported instances must own their files.");
            var target = Path.Combine(destination, Path.GetFileName(entry));
            if ((attributes & FileAttributes.Directory) != 0)
                CopyTree(entry, target);
            else
                File.Copy(entry, target, overwrite: false);
        }
    }

    /// <summary>Selects an existing instance by id or unique display name.</summary>
    public async Task<SunriseLocalInstance> SelectAsync(
        string idOrName,
        CancellationToken ct)
    {
        var document = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = Find(document.Instances, idOrName);
        SunriseLocalInstance? selected = null;
        await MutateAsync(
            current =>
            {
                var resolved = Find(current.Instances, found.Id);
                selected = resolved with { Selected = true };
                return current with
                {
                    Instances = current.Instances
                        .Select(item => item with { Selected = item.Id == resolved.Id })
                        .ToArray(),
                };
            },
            document,
            ct).ConfigureAwait(false);
        return selected!;
    }

    /// <summary>Removes one instance's record; its game folder stays for the player to inspect.</summary>
    public async Task<bool> RemoveAsync(string idOrName, CancellationToken ct)
    {
        var document = await ReadCoreAsync(ct).ConfigureAwait(false);
        var found = Find(document.Instances, idOrName);
        await MutateAsync(
            current =>
            {
                if (current.Instances.Count <= 1)
                    throw new InvalidOperationException(
                        "The last Sunrise instance cannot be removed.");
                var remaining = current.Instances
                    .Where(item => item.Id != found.Id)
                    .ToArray();
                if (!remaining.Any(item => item.Selected))
                    remaining = remaining
                        .Select((item, index) => item with { Selected = index == 0 })
                        .ToArray();
                return current with { Instances = remaining };
            },
            document,
            ct).ConfigureAwait(false);
        return true;
    }

    private async Task<SunriseStateDocument> ReadCoreAsync(CancellationToken ct)
    {
        var stored = await Store.GetAsync<SunriseStateDocument>(StateEntity, ct).ConfigureAwait(false);
        if (stored is not null)
            return Normalize(stored);

        if (File.Exists(_path))
        {
            var legacy = await ReadLegacyAsync(ct).ConfigureAwait(false);
            var added = await Atomic.TryAddAsync(StateEntity, legacy, ct).ConfigureAwait(false);
            if (added.Written)
            {
                MoveLegacyFile();
                return Normalize(legacy);
            }

            if (added.Status == StoreWriteStatus.TypeMismatch)
            {
                throw new InvalidOperationException(
                    $"Sunrise's old instance file '{_path}' could not be imported: the launcher "
                    + "store address is occupied by another type. The file was left in place.");
            }

            stored = await Store.GetAsync<SunriseStateDocument>(StateEntity, ct)
                .ConfigureAwait(false);
            if (stored is null)
            {
                throw new InvalidOperationException(
                    $"Sunrise's old instance file '{_path}' could not be imported "
                    + $"({added.Status}): the launcher store holds no Sunrise state document. "
                    + "The file was left in place.");
            }

            var kept = Normalize(stored);
            if (!SameDocument(kept, legacy))
            {
                throw new InvalidOperationException(
                    $"Sunrise's old instance file '{_path}' was not imported: the launcher store "
                    + "already holds a different Sunrise state. The file was left in place.");
            }

            MoveLegacyFile();
            return kept;
        }

        return Normalize(stored ?? new SunriseStateDocument(CurrentSchema, []));
    }

    private async Task<SunriseStateDocument> MutateAsync(
        Func<SunriseStateDocument, SunriseStateDocument> mutate,
        SunriseStateDocument read,
        CancellationToken ct)
    {
        await Atomic.TryAddAsync(StateEntity, Normalize(read), ct).ConfigureAwait(false);
        var write = await Atomic.UpdateAsync(StateEntity, mutate, ct).ConfigureAwait(false);
        var value = write.Value;
        if (!write.Written || value is null)
            throw new InvalidOperationException(
                "Sunrise instances could not be updated in the launcher store.");
        return value;
    }

    private void MoveLegacyFile()
    {
        if (!File.Exists(_path))
            return;
        try
        {
            File.Move(_path, BackupPath, overwrite: true);
        }
        catch (FileNotFoundException)
        {
            // Another process completed the same import and already moved the file.
        }
        catch (IOException exception)
        {
            if (!File.Exists(BackupPath))
            {
                throw new InvalidOperationException(
                    $"Sunrise's old instance file '{_path}' was imported but could not be moved "
                    + $"to '{BackupPath}'; move it aside by hand to finish the migration.",
                    exception);
            }
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new InvalidOperationException(
                $"Sunrise's old instance file '{_path}' was imported but cannot be moved to "
                + $"'{BackupPath}'; move it aside by hand to finish the migration.",
                exception);
        }
    }

    private async Task<SunriseStateDocument> ReadLegacyAsync(CancellationToken ct)
    {
        try
        {
            await using var stream = File.OpenRead(_path);
            var document = await JsonSerializer.DeserializeAsync<SunriseStateDocument>(
                stream, LegacyOptions, ct).ConfigureAwait(false);
            if (document is null)
                throw new InvalidOperationException($"Sunrise instances at {_path} are empty.");
            return Normalize(document);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"Sunrise instances at {_path} are not valid JSON: {exception.Message}", exception);
        }
    }

    private SunriseStateDocument Normalize(SunriseStateDocument document)
    {
        if (document.Schema != CurrentSchema)
        {
            throw new InvalidOperationException(
                $"Sunrise instances at {_path} use schema {document.Schema}; this launcher "
                + $"understands schema {CurrentSchema}.");
        }

        if (document.Instances is null)
        {
            throw new InvalidOperationException(
                $"Sunrise instances at {_path} are incomplete: the 'instances' array is missing. "
                + "A document must declare an explicit array; move the file aside to start fresh.");
        }

        return document with { Instances = document.Instances.ToArray() };
    }

    private static bool SameDocument(SunriseStateDocument left, SunriseStateDocument right)
    {
        return left.Schema == right.Schema
            && left.Instances.SequenceEqual(right.Instances);
    }

    private SunriseStateDocument Default(SunriseStateDocument document)
    {
        return document with
        {
            Instances =
            [
                new SunriseLocalInstance("sunrise", "Sunrise", _layout.GameHome, true),
            ],
        };
    }

    private static void EnsureUnique(SunriseStateDocument document, string name)
    {
        var id = Slug(name);
        if (document.Instances.Any(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"A Sunrise instance named '{name}' exists.");
        }
    }

    private static void DeleteEmptyDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static SunriseLocalInstance Find(
        IReadOnlyList<SunriseLocalInstance> instances,
        string idOrName)
    {
        var byId = instances.FirstOrDefault(item =>
            string.Equals(item.Id, idOrName, StringComparison.OrdinalIgnoreCase));
        if (byId is not null)
            return byId;
        var matches = instances.Where(item =>
            string.Equals(item.Name, idOrName, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length switch
        {
            1 => matches[0],
            0 => throw new InvalidOperationException(
                $"No Sunrise instance '{idOrName}'. Run: rl sunrise instances"),
            _ => throw new InvalidOperationException(
                $"Sunrise instance name '{idOrName}' is ambiguous; use one of: "
                + string.Join(", ", matches.Select(item => item.Id))),
        };
    }

    private static string Slug(string name)
    {
        var slug = new string(name
            .Trim()
            .ToLowerInvariant()
            .Select(character =>
                char.IsAsciiLetterOrDigit(character) ? character : '-')
            .ToArray()).Trim('-');
        return slug.Length == 0 ? "sunrise" : slug;
    }
}
