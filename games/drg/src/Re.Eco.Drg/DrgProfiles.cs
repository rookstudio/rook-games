using System.Text.Json;
using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>Owns named DRG profiles under the launcher data root. A profile is a document listing
/// mods; the pak bytes live once in the content-addressed library and are never copied per profile.
/// All document writes are atomic.</summary>
public sealed class DrgProfiles
{
    /// <summary>The name created on first use.</summary>
    public const string DefaultName = "default";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly DrgLayout _layout;

    /// <summary>Creates the store over one layout.</summary>
    public DrgProfiles(DrgLayout layout) =>
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));

    /// <summary>The layout this store writes.</summary>
    public DrgLayout Layout => _layout;

    /// <summary>Serializes profile mutations across commands and launcher processes. The returned
    /// handle owns a launcher-root lock file; disposal releases it.</summary>
    public IDisposable Lock()
    {
        DrgConfinement.EnsureDirectory(_layout.LauncherRoot);
        var path = Path.Combine(_layout.LauncherRoot, "profiles.lock");
        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                return new FileStream(
                    path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                    1, FileOptions.None);
            }
            catch (IOException) when (attempt < 199)
            {
                Thread.Sleep(25);
            }
        }
        throw new IOException(
            "Another launcher operation is changing the DRG profile library; try again.");
    }

    /// <summary>The active profile name, or null when none is recorded.</summary>
    public string? ActiveName
    {
        get
        {
            if (!File.Exists(_layout.ActiveProfileFile))
                return null;
            var name = File.ReadAllText(_layout.ActiveProfileFile).Trim();
            return PathSafety.TryFileStem(name, 64, out _) ? name : null;
        }
    }

    /// <summary>Every valid profile on disk, ordered by name.</summary>
    public IReadOnlyList<DrgProfileSummary> List()
    {
        var active = ActiveName;
        var result = new List<DrgProfileSummary>();
        if (!Directory.Exists(_layout.ProfilesRoot))
            return result;
        foreach (var directory in Directory.EnumerateDirectories(_layout.ProfilesRoot)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (!PathSafety.TryFileStem(name, 64, out _)
                || !File.Exists(_layout.ProfileFile(name)))
            {
                continue;
            }
            var document = TryRead(name);
            result.Add(new DrgProfileSummary(
                name,
                string.Equals(name, active, StringComparison.Ordinal),
                document?.Mods.Count ?? 0,
                document?.Mods.Count(mod => mod.Enabled) ?? 0,
                directory)
            {
                Readable = document is not null,
                DisplayName = document?.DisplayName ?? name,
            });
        }
        return result;
    }

    /// <summary>Creates and records the default profile on first run; returns the active name.</summary>
    public string EnsureDefaultActive()
    {
        DrgConfinement.EnsureDirectory(
            _layout.LauncherRoot,
            DrgConfinement.Relative(_layout.LauncherRoot, _layout.ProfilesRoot));
        var active = ActiveName;
        if (active is not null && File.Exists(_layout.ProfileFile(active)))
            return active;
        var names = List();
        if (names.Count == 0)
            Create(DefaultName);
        active = names.FirstOrDefault(profile => string.Equals(
                profile.Name, DefaultName, StringComparison.Ordinal) && profile.Readable)?.Name
            ?? names.FirstOrDefault(profile => profile.Readable)?.Name
            ?? names.FirstOrDefault()?.Name
            ?? DefaultName;
        WriteActive(active);
        return active;
    }

    /// <summary>Creates a profile and its document. A profile with the same name is refused.</summary>
    public DrgProfileSummary Create(string name)
    {
        DrgLayout.ValidateProfileName(name);
        var root = _layout.ProfileRoot(name);
        if (Directory.Exists(root) || File.Exists(_layout.ProfileFile(name)))
            throw new InvalidOperationException($"Profile '{name}' already exists at {root}.");
        var document = new DrgProfileDocument(
            name, DrgProfileDocument.CurrentSchema, DateTimeOffset.UtcNow, []);
        Save(document);
        return new DrgProfileSummary(name, false, 0, 0, root);
    }

    /// <summary>Reads one profile document.</summary>
    public DrgProfileDocument Read(string name)
    {
        DrgLayout.ValidateProfileName(name);
        var path = _layout.ProfileFile(name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Profile '{name}' does not exist.", path);
        DrgProfileDocument? document;
        try
        {
            document = AtomicFile.ReadJson<DrgProfileDocument>(path, Json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Profile '{name}' is not readable JSON.", exception);
        }
        if (document is null)
            throw new InvalidDataException($"Profile '{name}' is not readable JSON.");
        Validate(name, document);
        return document with { Name = name };
    }

    /// <summary>Replaces one profile document atomically.</summary>
    public void Save(DrgProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        DrgLayout.ValidateProfileName(document.Name);
        DrgConfinement.WriteFile(
            _layout.LauncherRoot,
            DrgConfinement.Relative(_layout.LauncherRoot, _layout.ProfileFile(document.Name)),
            JsonSerializer.SerializeToUtf8Bytes(document, Json));
    }

    /// <summary>Relabel a profile without moving its deployment, backups or active marker.</summary>
    public DrgProfileSummary Rename(string source, string label)
    {
        DrgLayout.ValidateProfileName(label);
        using var mutation = Lock();
        var document = Read(source);
        if (List().Any(p => p.Name != source && string.Equals(p.DisplayName, label, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Profile '{label}' already exists.");
        Save(document with { DisplayName = label });
        return new DrgProfileSummary(source, ActiveName == source, document.Mods.Count,
            document.Mods.Count(mod => mod.Enabled), _layout.ProfileRoot(source)) { DisplayName = label };
    }

    /// <summary>Copies one profile's document and enabled states under a new name.</summary>
    public DrgProfileSummary Clone(string source, string target)
    {
        DrgLayout.ValidateProfileName(source);
        DrgLayout.ValidateProfileName(target);
        using var mutation = Lock();
        var document = Read(source);
        var root = _layout.ProfileRoot(target);
        if (Directory.Exists(root) || List().Any(p => string.Equals(p.DisplayName, target, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Profile '{target}' already exists.");
        Save(document with
        {
            Name = target,
            DisplayName = null,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        return new DrgProfileSummary(target, false, document.Mods.Count, document.Mods.Count(mod => mod.Enabled), root);
    }

    /// <summary>Switches the active profile. The installed pak is not rebuilt here.</summary>
    public DrgProfileResult Use(string name)
    {
        DrgLayout.ValidateProfileName(name);
        if (!File.Exists(_layout.ProfileFile(name)))
            throw new FileNotFoundException($"Profile '{name}' does not exist.");
        var previous = ActiveName;
        WriteActive(name);
        var document = Read(name);
        return new DrgProfileResult(
            new DrgProfileSummary(
                name, true, document.Mods.Count, document.Mods.Count(mod => mod.Enabled),
                _layout.ProfileRoot(name)) { DisplayName = document.DisplayName ?? name },
            previous,
            []);
    }

    /// <summary>Deletes an inactive profile. Library pak files are shared and never removed here.</summary>
    public void Delete(string name)
    {
        DrgLayout.ValidateProfileName(name);
        if (string.Equals(ActiveName, name, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Profile '{name}' is active. Switch to another profile before deleting it.");
        }
        var root = _layout.ProfileRoot(name);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Profile '{name}' does not exist.");
        DrgConfinement.DeleteDirectory(
            _layout.LauncherRoot,
            DrgConfinement.Relative(_layout.LauncherRoot, _layout.ProfileRoot(name)));
    }

    /// <summary>Reads a document without throwing when the file is absent or malformed.</summary>
    public DrgProfileDocument? TryRead(string name)
    {
        try
        {
            return Read(name);
        }
        catch (Exception exception) when (exception is IOException
            or InvalidDataException
            or JsonException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Validate(string name, DrgProfileDocument document)
    {
        if (document.SchemaVersion > DrgProfileDocument.CurrentSchema)
        {
            throw new InvalidDataException(
                $"Profile '{name}' uses schema {document.SchemaVersion}; this launcher supports "
                + $"{DrgProfileDocument.CurrentSchema}.");
        }
        if (document.Mods is null)
            throw new InvalidDataException($"Profile '{name}' has no mod list.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mod in document.Mods)
        {
            if (mod is null)
                throw new InvalidDataException($"Profile '{name}' contains a null mod entry.");
            if (!PathSafety.TryFileStem(mod.Name, 80, out var reason))
                throw new InvalidDataException($"Profile '{name}' has an invalid mod name: {reason}");
            if (!names.Add(mod.Name))
                throw new InvalidDataException($"Profile '{name}' contains duplicate mod '{mod.Name}'.");
            if (mod.Sha256 is null || mod.Sha256.Length != 64
                || !mod.Sha256.All(character => char.IsAsciiHexDigit(character)))
                throw new InvalidDataException($"Profile '{name}' has an invalid SHA-256 for '{mod.Name}'.");
            if (mod.Size < 0)
                throw new InvalidDataException($"Profile '{name}' has a negative size for '{mod.Name}'.");
            if (string.IsNullOrWhiteSpace(mod.Source))
                throw new InvalidDataException($"Profile '{name}' has no source for '{mod.Name}'.");
            if (!string.IsNullOrWhiteSpace(mod.Url)
                && (!Uri.TryCreate(mod.Url, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https")))
                throw new InvalidDataException($"Profile '{name}' has an invalid URL for '{mod.Name}'.");
            if (mod.ModIoModId is < 0 || mod.ModIoFileId is < 0)
                throw new InvalidDataException(
                    $"Profile '{name}' has a negative mod.io id for '{mod.Name}'.");
            if (mod.ModIoFileId is not null && mod.ModIoModId is null)
                throw new InvalidDataException(
                    $"Profile '{name}' has a mod.io file id without a mod id for '{mod.Name}'.");
            if (mod.ModIoDependencies is { } dependencies
                && dependencies.Any(id => id <= 0))
                throw new InvalidDataException(
                    $"Profile '{name}' has an invalid mod.io dependency id for '{mod.Name}'.");
        }
    }

    private void WriteActive(string name)
    {
        DrgConfinement.WriteFile(
            _layout.LauncherRoot,
            "active-profile",
            System.Text.Encoding.UTF8.GetBytes(name + "\n"));
    }
}
