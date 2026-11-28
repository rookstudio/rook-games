using System.Text.Json;

namespace Re.Eco.Sunrise;

/// <summary>Where this launcher keeps Sunrise without Sunrise's launcher: installed builds,
/// prepared resources, game homes, Minecraft caches and the runtime it manages.</summary>
public sealed class SunriseLayout
{
    /// <summary>Creates a layout rooted in the product's durable data folder.</summary>
    public SunriseLayout(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        Versions = Path.Combine(Root, "versions");
        GameHome = Path.Combine(Root, "game");
        Instances = Path.Combine(Root, "instances");
        Cache = Path.Combine(Root, "cache");
        Runtime = Path.Combine(Root, "runtime");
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

/// <summary>Reads and writes the local instance list atomically.</summary>
public sealed class SunriseState(SunriseLayout layout)
{
    private const int CurrentSchema = 1;
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path = Path.Combine(layout.Root, "instances.json");

    /// <summary>The instance list, creating the default instance when the file is absent.</summary>
    public async Task<IReadOnlyList<SunriseLocalInstance>> ListAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = await ReadAsync(ct).ConfigureAwait(false);
            if (document.Instances.Count == 0)
            {
                document = Default(document);
                await WriteAsync(document, ct).ConfigureAwait(false);
            }
            Directory.CreateDirectory(document.Instances[0].Home);
            return document.Instances;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Adds a named instance and selects it.</summary>
    public async Task<SunriseLocalInstance> CreateAsync(
        string name,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var clean = name.Trim();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = await ReadAsync(ct).ConfigureAwait(false);
            var id = Slug(clean);
            if (document.Instances.Any(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"A Sunrise instance named '{clean}' exists.");
            }

            var home = Path.Combine(layout.Instances, id);
            Directory.CreateDirectory(home);
            var created = new SunriseLocalInstance(id, clean, home, true);
            var instances = document.Instances
                .Select(item => item with { Selected = false })
                .Append(created)
                .ToArray();
            await WriteAsync(document with { Instances = instances }, ct).ConfigureAwait(false);
            return created;
        }
        finally
        {
            _gate.Release();
        }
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
        if (!Directory.Exists(from))
            throw new InvalidOperationException($"Source folder '{from}' does not exist.");
        if (from.StartsWith(Path.GetFullPath(layout.Root) + Path.DirectorySeparatorChar,
                StringComparison.Ordinal))
            throw new InvalidOperationException(
                "The import source must live outside the launcher-owned Sunrise root.");

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = await ReadAsync(ct).ConfigureAwait(false);
            var id = Slug(clean);
            if (document.Instances.Any(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, clean, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException($"A Sunrise instance named '{clean}' exists.");
            }

            var home = Path.Combine(layout.Instances, id);
            if (Directory.Exists(home) && Directory.EnumerateFileSystemEntries(home).Any())
                throw new InvalidOperationException(
                    $"Instance folder '{home}' already contains files; refusing to overwrite it.");
            try
            {
                CopyTree(from, home);
                var created = new SunriseLocalInstance(id, clean, home, true)
                {
                    Kind = kind,
                };
                var instances = document.Instances
                    .Select(item => item with { Selected = false })
                    .Append(created)
                    .ToArray();
                await WriteAsync(document with { Instances = instances }, ct).ConfigureAwait(false);
                return created;
            }
            catch
            {
                try
                {
                    if (Directory.Exists(home))
                        Directory.Delete(home, recursive: true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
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
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = await ReadAsync(ct).ConfigureAwait(false);
            var found = Find(document.Instances, idOrName);
            var instances = document.Instances
                .Select(item => item with { Selected = item.Id == found.Id })
                .ToArray();
            await WriteAsync(document with { Instances = instances }, ct).ConfigureAwait(false);
            return found with { Selected = true };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes one instance's record; its game folder stays for the player to inspect.</summary>
    public async Task<bool> RemoveAsync(string idOrName, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var document = await ReadAsync(ct).ConfigureAwait(false);
            var found = Find(document.Instances, idOrName);
            if (document.Instances.Count <= 1)
                throw new InvalidOperationException("The last Sunrise instance cannot be removed.");
            var remaining = document.Instances
                .Where(item => item.Id != found.Id)
                .ToArray();
            if (!remaining.Any(item => item.Selected))
                remaining = remaining
                    .Select((item, index) => item with { Selected = index == 0 })
                    .ToArray();
            await WriteAsync(document with { Instances = remaining }, ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Document> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path))
            return new Document(CurrentSchema, Array.Empty<SunriseLocalInstance>());

        try
        {
            await using var stream = File.OpenRead(_path);
            var document = await JsonSerializer.DeserializeAsync<Document>(stream, Options, ct)
                .ConfigureAwait(false);
            if (document is null || document.Schema != CurrentSchema)
                throw new InvalidOperationException(
                    $"Sunrise instances at {_path} use an unsupported schema.");
            return document with { Instances = document.Instances.ToArray() };
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"Sunrise instances at {_path} are not valid JSON: {exception.Message}", exception);
        }
    }

    private async Task WriteAsync(Document document, CancellationToken ct)
    {
        Directory.CreateDirectory(layout.Root);
        var temporary = _path + $".{Guid.NewGuid():n}.tmp";
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, document, Options, ct)
                    .ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private Document Default(Document document)
    {
        Directory.CreateDirectory(layout.GameHome);
        return document with
        {
            Instances =
            [
                new SunriseLocalInstance("sunrise", "Sunrise", layout.GameHome, true),
            ],
        };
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

    private sealed record Document(int Schema, IReadOnlyList<SunriseLocalInstance> Instances);
}
