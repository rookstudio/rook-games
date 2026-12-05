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
                directory));
        }
        return result;
    }

    /// <summary>Creates and records the default profile on first run; returns the active name.</summary>
    public string EnsureDefaultActive()
    {
        Directory.CreateDirectory(_layout.ProfilesRoot);
        var active = ActiveName;
        if (active is not null && File.Exists(_layout.ProfileFile(active)))
            return active;
        var names = List();
        if (names.Count == 0)
            Create(DefaultName);
        active = names.FirstOrDefault(profile => string.Equals(
                profile.Name, DefaultName, StringComparison.Ordinal))?.Name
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
        Directory.CreateDirectory(root);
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
        var document = AtomicFile.ReadJson<DrgProfileDocument>(path, Json)
            ?? throw new InvalidDataException($"Profile '{name}' is not readable JSON.");
        if (document.SchemaVersion > DrgProfileDocument.CurrentSchema)
        {
            throw new InvalidDataException(
                $"Profile '{name}' uses schema {document.SchemaVersion}; this launcher supports "
                + $"{DrgProfileDocument.CurrentSchema}.");
        }
        return document with { Name = name };
    }

    /// <summary>Replaces one profile document atomically.</summary>
    public void Save(DrgProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        DrgLayout.ValidateProfileName(document.Name);
        Directory.CreateDirectory(_layout.ProfileRoot(document.Name));
        AtomicFile.WriteJson(_layout.ProfileFile(document.Name), document, Json);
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
                _layout.ProfileRoot(name)),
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
        Directory.Delete(root, recursive: true);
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

    private void WriteActive(string name)
    {
        Directory.CreateDirectory(_layout.LauncherRoot);
        AtomicFile.Write(
            _layout.ActiveProfileFile,
            System.Text.Encoding.UTF8.GetBytes(name + "\n"));
    }
}
