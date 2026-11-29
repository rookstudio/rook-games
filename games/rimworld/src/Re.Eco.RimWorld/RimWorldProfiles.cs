using System.Globalization;

namespace Re.Eco.RimWorld;

/// <summary>One profile on disk and the file that holds it.</summary>
public sealed record RimWorldProfileFile(RimWorldProfile Profile, string Path);

/// <summary>Stores named load-order profiles as JSON under
/// <c>&lt;ProductPaths.Data&gt;/rimworld/profiles</c>. Names are one safe path segment, saves and
/// removals are planned under the launcher's declared data root and applied through the platform
/// journal, and overwriting or importing an existing name requires an explicit flag.</summary>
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
    /// write is relative to; the path and bytes are unchanged.</summary>
    public RimWorldProfileFile Export(string name, string destination)
    {
        var stored = Load(name)
            ?? throw new InvalidOperationException(
                $"Profile '{name}' does not exist under {Directory}. Run: rl rimworld profiles list");
        var target = System.IO.Path.GetFullPath(destination);
        var root = System.IO.Path.GetDirectoryName(target)
            ?? throw new InvalidOperationException(
                $"'{target}' has no parent directory to write into.");
        Journal.Apply(
            [
                RimWorldSteps.Write(
                    root,
                    System.IO.Path.GetFileName(target),
                    RimWorldAtomicFile.SerializeJson(stored.Profile)),
            ]);
        return new RimWorldProfileFile(stored.Profile, target);
    }

    /// <summary>Imports a profile JSON file into the store under its own or an explicit name.</summary>
    public RimWorldProfileFile Import(string source, string? name, bool overwrite)
    {
        var profile = ReadExternal(source);
        var effectiveName = string.IsNullOrWhiteSpace(name) ? profile.Name : name;
        var stamped = profile with
        {
            Name = RimWorldNames.RequireProfileName(effectiveName),
            SchemaVersion = RimWorldProfile.CurrentSchemaVersion,
            SavedAt = profile.SavedAt == default ? DateTimeOffset.UtcNow : profile.SavedAt,
        };
        return Save(stamped, overwrite);
    }

    /// <summary>Reads a profile JSON file without writing it.</summary>
    public static RimWorldProfile ReadExternal(string path)
    {
        var profile = RimWorldAtomicFile.ReadJson<RimWorldProfile>(path)
            ?? throw new InvalidOperationException(
                $"Cannot read a RimWorld profile from {System.IO.Path.GetFullPath(path)}. "
                + "The file must be JSON with schemaVersion, name, gameVersion, savedAt and activeMods.");
        if (profile.SchemaVersion > RimWorldProfile.CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Profile schema {profile.SchemaVersion.ToString(CultureInfo.InvariantCulture)} is "
                + $"newer than this launcher supports ({RimWorldProfile.CurrentSchemaVersion}).");
        }
        _ = RimWorldNames.RequireProfileName(profile.Name);
        return profile;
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
