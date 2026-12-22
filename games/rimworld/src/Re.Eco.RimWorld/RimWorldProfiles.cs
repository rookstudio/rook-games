using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Re.Eco.RimWorld;

/// <summary>One profile on disk and the file that holds it.</summary>
public sealed record RimWorldProfileFile(RimWorldProfile Profile, string Path);

/// <summary>Stores named load-order profiles as JSON under
/// <c>&lt;ProductPaths.Data&gt;/rimworld/profiles</c>. Names are one safe path segment, saves and
/// removals are planned under the launcher's declared data root and applied through the platform
/// journal, and overwriting or importing an existing name requires an explicit flag. Import and
/// export also speak RimWorld's <c>ModsConfig.xml</c> shape for RimPy/RimSort interchange.</summary>
public sealed class RimWorldProfileStore(string profilesDirectory, IRimWorldJournal? journal = null)
{
    private readonly IRimWorldJournal? _journal = journal;

    /// <summary>The absolute profiles directory.</summary>
    public string Directory { get; } = System.IO.Path.TrimEndingDirectorySeparator(
        System.IO.Path.GetFullPath(profilesDirectory));

    /// <summary>The absolute directory every profile target is relative to: the launcher's RimWorld
    /// data root, one level above <see cref="Directory"/>.</summary>
    public string Root { get; } = RootOf(System.IO.Path.TrimEndingDirectorySeparator(
        System.IO.Path.GetFullPath(profilesDirectory)));

    /// <summary>Lists every readable profile, alphabetically by name.</summary>
    public IReadOnlyList<RimWorldProfileFile> List()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        var profiles = new List<RimWorldProfileFile>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(Directory, "*.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            var profile = RimWorldAtomicFile.ReadJson<RimWorldProfile>(path);
            if (profile is not null && RimWorldNames.IsSafeFileStem(profile.Name))
                profiles.Add(new RimWorldProfileFile(profile, path));
        }
        return profiles
            .OrderBy(file => file.Profile.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Loads one profile by name, or null when it does not exist.</summary>
    public RimWorldProfileFile? Load(string name)
    {
        var path = PathFor(name);
        var profile = RimWorldAtomicFile.ReadJson<RimWorldProfile>(path);
        return profile is null ? null : new RimWorldProfileFile(profile, path);
    }

    /// <summary>Plans a profile file under the data root and applies it, refusing an existing name
    /// unless <paramref name="overwrite"/>.</summary>
    public RimWorldProfileFile Save(RimWorldProfile profile, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var name = RimWorldNames.RequireProfileName(profile.Name);
        var path = PathFor(name);
        if (File.Exists(path) && !overwrite)
        {
            throw new InvalidOperationException(
                $"Profile '{name}' already exists at {path}. Re-run with --overwrite to replace it.");
        }
        var stamped = profile with
        {
            Name = name,
            SchemaVersion = RimWorldProfile.CurrentSchemaVersion,
            SavedAt = profile.SavedAt == default ? DateTimeOffset.UtcNow : profile.SavedAt,
        };
        Journal.Apply(
            [
                RimWorldSteps.Write(
                    Root, RelativeFor(name), RimWorldAtomicFile.SerializeJson(stamped)),
            ]);
        return new RimWorldProfileFile(stamped, path);
    }

    /// <summary>Deletes one profile through the journal; returns false when it did not exist.</summary>
    public bool Delete(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path))
            return false;
        Journal.Apply([RimWorldSteps.Delete(Root, RelativeFor(name))]);
        return true;
    }

    /// <summary>Writes a copy of a stored profile to an explicit destination. The destination is a
    /// place the person named rather than launcher storage, so its own directory is the root the
    /// write is relative to. A <c>.xml</c> destination gets RimWorld's <c>ModsConfig.xml</c> shape
    /// for RimPy/RimSort; any other destination gets the profile JSON. <paramref name="knownExpansions"/>
    /// is the installed official package ids, written as <c>knownExpansions</c> so an imported
    /// document matches the game's own copy instead of claiming no expansion is known.</summary>
    public RimWorldProfileFile Export(
        string name,
        string destination,
        IReadOnlyList<string>? knownExpansions = null)
    {
        var stored = Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {Directory}. Run: rl rimworld profiles list");
        var target = System.IO.Path.GetFullPath(destination);
        var root = System.IO.Path.GetDirectoryName(target)
            ?? throw new InvalidOperationException(
                $"'{target}' has no parent directory to write into.");
        var bytes = RenderExport(stored.Profile, target, knownExpansions);
        Journal.Apply(
            [RimWorldSteps.Write(root, System.IO.Path.GetFileName(target), bytes)]);
        return new RimWorldProfileFile(stored.Profile, target);
    }

    /// <summary>Renders the exported bytes for one destination path without writing them. A
    /// <c>.xml</c> destination gets RimWorld's <c>ModsConfig.xml</c> shape; every other destination
    /// gets the profile JSON.</summary>
    internal static byte[] RenderExport(
        RimWorldProfile profile,
        string destination,
        IReadOnlyList<string>? knownExpansions = null) =>
        IsXmlPath(destination)
            ? SerializeModsConfig(profile, knownExpansions)
            : RimWorldAtomicFile.SerializeJson(profile);

    /// <summary>Imports a profile JSON or <c>ModsConfig.xml</c> file into the store under its own
    /// or an explicit name. <paramref name="originalSourcePath"/> names the host-selected file the
    /// module staged; it keeps a ModsConfig.xml profile name and error text tied to the selected
    /// file instead of the private staged copy.</summary>
    public RimWorldProfileFile Import(
        string source,
        string? name,
        bool overwrite,
        string? originalSourcePath = null)
    {
        var profile = ReadExternal(source, originalSourcePath);
        var effectiveName = string.IsNullOrWhiteSpace(name) ? profile.Name : name;
        var stamped = profile with
        {
            Name = RimWorldNames.RequireProfileName(effectiveName),
            SchemaVersion = RimWorldProfile.CurrentSchemaVersion,
            SavedAt = profile.SavedAt == default ? DateTimeOffset.UtcNow : profile.SavedAt,
        };
        return Save(stamped, overwrite);
    }

    /// <summary>Reads a profile JSON file or a RimWorld <c>ModsConfig.xml</c> without writing it.</summary>
    public static RimWorldProfile ReadExternal(string path, string? originalSourcePath = null)
    {
        if (LooksLikeXml(path))
            return ReadModsConfig(path, originalSourcePath);
        var profile = RimWorldAtomicFile.ReadJson<RimWorldProfile>(path)
            ?? throw new InvalidOperationException(
                $"Cannot read a RimWorld profile from {System.IO.Path.GetFullPath(originalSourcePath ?? path)}. "
                + "The file must be JSON with schemaVersion, name, gameVersion, savedAt and activeMods, "
                + "or ModsConfig.xml with a ModsConfigData root.");
        if (profile.SchemaVersion > RimWorldProfile.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Profile schema {profile.SchemaVersion.ToString(CultureInfo.InvariantCulture)} is "
                + $"newer than this launcher supports ({RimWorldProfile.CurrentSchemaVersion}).");
        }
        _ = RimWorldNames.RequireProfileName(profile.Name);
        return profile;
    }

    /// <summary>Parses RimWorld's <c>ModsConfig.xml</c>: the version's major.minor pair and the
    /// active package ids in file order. The name comes from the file stem because the document has
    /// no profile name of its own.</summary>
    private static RimWorldProfile ReadModsConfig(string path, string? originalSourcePath = null)
    {
        var target = System.IO.Path.GetFullPath(path);
        var display = System.IO.Path.GetFullPath(originalSourcePath ?? path);
        XDocument document;
        try
        {
            document = XDocument.Load(target, LoadOptions.None);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or XmlException)
        {
            throw new InvalidOperationException(
                $"Cannot read a RimWorld ModsConfig.xml from {display}: {exception.Message}. "
                + "Expected <ModsConfigData> with <version> and an optional "
                + "<activeMods><li>package.id</li></activeMods> list.", exception);
        }
        var root = document.Root;
        if (root is null
            || !string.Equals(root.Name.LocalName, "ModsConfigData", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Cannot read a RimWorld ModsConfig.xml from {display}. "
                + "Expected a <ModsConfigData> root with <version> and <activeMods>.");
        }
        var versionText = root.Elements()
            .FirstOrDefault(element => string.Equals(
                element.Name.LocalName, "version", StringComparison.OrdinalIgnoreCase))
            ?.Value;
        var activeElement = root.Elements()
            .FirstOrDefault(element => string.Equals(
                element.Name.LocalName, "activeMods", StringComparison.OrdinalIgnoreCase));
        IReadOnlyList<string> active = [];
        if (activeElement is not null)
        {
            active = activeElement.Elements()
                .Where(child => string.Equals(
                    child.Name.LocalName, "li", StringComparison.OrdinalIgnoreCase))
                .Select(child => child.Value.Trim())
                .Where(value => value.Length > 0)
                .ToArray();
        }
        return new RimWorldProfile(
            RimWorldProfile.CurrentSchemaVersion,
            System.IO.Path.GetFileNameWithoutExtension(originalSourcePath ?? target),
            RimWorldVersion.Parse(versionText)?.MajorMinor,
            DateTimeOffset.UtcNow,
            active);
    }

    /// <summary>Renders the <c>ModsConfig.xml</c> shape RimPy and RimSort read. RimWorld stores
    /// package ids, not folder names, in <c>knownExpansions</c>.</summary>
    private static byte[] SerializeModsConfig(
        RimWorldProfile profile,
        IReadOnlyList<string>? knownExpansions)
    {
        var document = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement(
                "ModsConfigData",
                new XElement("version", profile.GameVersion ?? "1.6.0"),
                new XElement(
                    "activeMods",
                    profile.ActiveMods.Select(id => new XElement("li", id))),
                new XElement(
                    "knownExpansions",
                    (knownExpansions ?? [])
                        .Where(id => !string.IsNullOrWhiteSpace(id))
                        .Select(id => id.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .Select(id => new XElement("li", id)))));
        using var stream = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = true,
        };
        using (var writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return stream.ToArray();
    }

    private static bool IsXmlPath(string path) =>
        string.Equals(
            System.IO.Path.GetExtension(path), ".xml", StringComparison.OrdinalIgnoreCase);

    /// <summary>A file is XML when its extension says so or its first non-whitespace byte is
    /// <c>&lt;</c>; a missing or unreadable file falls through to the JSON reader.</summary>
    private static bool LooksLikeXml(string path)
    {
        if (IsXmlPath(path))
            return true;
        try
        {
            using var stream = File.OpenRead(path);
            int value;
            while ((value = stream.ReadByte()) >= 0)
            {
                if (!char.IsWhiteSpace((char)value))
                    return value == '<';
            }
            return false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string PathFor(string name)
    {
        RimWorldNames.RequireProfileName(name);
        return System.IO.Path.Combine(Directory, name + ".json");
    }

    private string RelativeFor(string name) =>
        $"{System.IO.Path.GetFileName(Directory)}/{name}.json";

    private IRimWorldJournal Journal => _journal
        ?? throw new InvalidOperationException(
            $"{Directory} is open for reading only; changing profiles needs the launcher's journal.");

    private static string RootOf(string absoluteDirectory) =>
        System.IO.Path.GetDirectoryName(absoluteDirectory)
        ?? throw new InvalidOperationException(
            $"'{absoluteDirectory}' has no parent directory to plan profile writes against.");
}
