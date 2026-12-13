using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Re.GameKit;

namespace Re.Eco.Sunrise;

/// <summary>One mod installed in an instance folder. Sunrise reads a content mod from
/// <c>sunrise-mods</c> and a native source mod from <c>sunrise-native-mods</c>; both carry the
/// same <c>sunrise-mod.toml</c> manifest, inside a <c>.smod</c> zip or in the folder itself.</summary>
/// <param name="Id">The manifest id; a stable file fallback when the manifest cannot be read.</param>
/// <param name="ManifestId">The manifest id, or null when the manifest is unreadable.</param>
/// <param name="Name">The manifest name, or the file/folder stem.</param>
/// <param name="Version">The manifest version, when it declares one.</param>
/// <param name="Source">The folder the mod was read from: <c>content</c> or <c>native</c>.</param>
/// <param name="File">The <c>.smod</c> file or mod folder name.</param>
/// <param name="Dependencies">Ids the manifest's top-level <c>[dependencies]</c> table names.</param>
/// <param name="DefaultEnabled">The manifest's <c>default_enabled</c>, true when omitted.</param>
/// <param name="Enabled">The player's choice: an explicit line wins, then the manifest default.</param>
/// <param name="ManifestRead">Whether a valid manifest id was read.</param>
/// <param name="Side">The manifest side, when it declares one.</param>
public sealed record SunriseLocalMod(
    string Id,
    string? ManifestId,
    string Name,
    string? Version,
    string Source,
    string File,
    IReadOnlyList<string> Dependencies,
    bool DefaultEnabled,
    bool Enabled,
    bool ManifestRead,
    string? Side);

/// <summary>The explicit switches in <c>sunrise-mods.txt</c>. A missing line is not a switch:
/// the manifest's <c>default_enabled</c> decides, exactly as the game's loader does.</summary>
public sealed record SunriseModSwitches(
    IReadOnlySet<string> Enabled,
    IReadOnlySet<string> Disabled);

/// <summary>Reads and writes the mod state the Sunrise game owns: the two mod folders and
/// <c>sunrise-mods.txt</c> beside <c>options.txt</c>. No mod code is executed and no archive is
/// extracted; only the manifest entry is parsed as text.</summary>
public static class SunriseMods
{
    /// <summary>The content-mod folder beside <c>options.txt</c>.</summary>
    public const string ContentDirectory = "sunrise-mods";

    /// <summary>The native source-mod folder beside <c>options.txt</c>.</summary>
    public const string NativeDirectory = "sunrise-native-mods";

    /// <summary>The enable-state file beside <c>options.txt</c>.</summary>
    public const string EnabledFile = "sunrise-mods.txt";

    private const int MaximumManifestBytes = 32 * 1024 * 1024;

    private static readonly Regex ModId = new(
        "^[a-z0-9_]{1,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Lists every readable content and native mod in one game folder. Entries sort by
    /// id, then file name, so a surface shows the same order on every read.</summary>
    public static IReadOnlyList<SunriseLocalMod> Read(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        var switches = ReadSwitches(home);
        var mods = new List<SunriseLocalMod>();
        ReadDirectory(Path.Combine(home, ContentDirectory), "content", switches, mods);
        ReadDirectory(Path.Combine(home, NativeDirectory), "native", switches, mods);
        return mods
            .OrderBy(mod => mod.Id, StringComparer.Ordinal)
            .ThenBy(mod => mod.File, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Reads <c>mod.&lt;id&gt;:true</c> and <c>mod.&lt;id&gt;:false</c> lines. The game
    /// splits each line at the first colon and trims the key and value; every other key, such as
    /// a <c>key.&lt;id&gt;.&lt;name&gt;</c> binding, is ignored here.</summary>
    public static SunriseModSwitches ReadSwitches(string home)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        var path = Path.Combine(home, EnabledFile);
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        var disabled = new HashSet<string>(StringComparer.Ordinal);
        string text;
        try
        {
            text = File.Exists(path) ? File.ReadAllText(path) : string.Empty;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return new SunriseModSwitches(enabled, disabled);
        }

        foreach (var line in text.Split('\n'))
        {
            var split = line.IndexOf(':');
            if (split <= 0)
                continue;
            var key = line[..split].Trim();
            if (!key.StartsWith("mod.", StringComparison.Ordinal))
                continue;
            var id = key[4..];
            if (id.Length == 0)
                continue;
            var value = line[(split + 1)..].Trim();
            if (string.Equals(value, "true", StringComparison.Ordinal))
                enabled.Add(id);
            else if (string.Equals(value, "false", StringComparison.Ordinal))
                disabled.Add(id);
        }

        return new SunriseModSwitches(enabled, disabled);
    }

    /// <summary>Writes the explicit choice for the named ids, one <c>mod.&lt;id&gt;:true|false</c>
    /// line each. Every unrelated line stays byte-identical, including <c>key.&lt;id&gt;</c>
    /// bindings and comments, and the replacement is atomic.</summary>
    public static async Task WriteEnabledAsync(
        string home,
        IReadOnlyCollection<string> ids,
        bool enabled,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(home);
        ArgumentNullException.ThrowIfNull(ids);
        if (!Directory.Exists(home))
        {
            throw new InvalidOperationException(
                $"Sunrise instance folder '{home}' does not exist.");
        }

        var targets = new HashSet<string>(
            ids.Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);
        var path = Path.Combine(home, EnabledFile);
        string text;
        try
        {
            text = File.Exists(path) ? await File.ReadAllTextAsync(path, ct).ConfigureAwait(false) : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(
                $"Sunrise's mod list at '{path}' could not be read: {exception.Message}", exception);
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);

        var written = new HashSet<string>(StringComparer.Ordinal);
        var value = enabled ? "true" : "false";
        for (var index = 0; index < lines.Count; index++)
        {
            var split = lines[index].IndexOf(':');
            if (split <= 0)
                continue;
            var key = lines[index][..split].Trim();
            if (!key.StartsWith("mod.", StringComparison.Ordinal))
                continue;
            var id = key[4..];
            if (!targets.Contains(id))
                continue;
            lines[index] = $"mod.{id}:{value}";
            written.Add(id);
        }

        foreach (var id in targets.Where(id => !written.Contains(id))
                     .OrderBy(id => id, StringComparer.Ordinal))
        {
            lines.Add($"mod.{id}:{value}");
        }

        var result = string.Join('\n', lines);
        if (result.Length > 0)
            result += "\n";
        await AtomicFile.WriteAsync(
            path,
            Encoding.UTF8.GetBytes(result),
            ct: ct).ConfigureAwait(false);
    }

    /// <summary>Parses the manifest fields the launcher renders. Unknown TOML tables and fields
    /// are ignored; only a missing or invalid <c>id</c> makes the manifest unreadable.</summary>
    public static bool TryParseManifest(
        string text,
        out SunriseModManifest manifest)
    {
        manifest = default!;
        string? id = null;
        string? name = null;
        string? version = null;
        string? side = null;
        var defaultEnabled = true;
        var dependencies = new List<string>();
        var section = string.Empty;
        foreach (var raw in text.Split('\n'))
        {
            var line = StripComment(raw).Trim();
            if (line.Length == 0)
                continue;
            if (line.StartsWith('[') && line.EndsWith(']') && !line.StartsWith("[[", StringComparison.Ordinal))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var split = line.IndexOf('=');
            if (split <= 0)
                continue;
            var key = Unquote(line[..split].Trim());
            if (key.Length == 0)
                continue;
            var value = line[(split + 1)..].Trim();
            if (section == "dependencies")
            {
                if (ModId.IsMatch(key) && !dependencies.Contains(key, StringComparer.Ordinal))
                    dependencies.Add(key);
                continue;
            }

            if (section.Length != 0)
                continue;
            switch (key)
            {
                case "id":
                    id = AsString(value);
                    break;
                case "name":
                    name = AsString(value);
                    break;
                case "version":
                    version = AsString(value);
                    break;
                case "side":
                    side = AsString(value);
                    break;
                case "default_enabled":
                    defaultEnabled = !string.Equals(value, "false", StringComparison.Ordinal);
                    break;
            }
        }

        if (id is null || !ModId.IsMatch(id))
            return false;

        manifest = new SunriseModManifest(
            id,
            string.IsNullOrWhiteSpace(name) ? id : name,
            string.IsNullOrWhiteSpace(version) ? null : version,
            defaultEnabled,
            string.IsNullOrWhiteSpace(side) ? null : side,
            dependencies.ToArray());
        return true;
    }

    private static void ReadDirectory(
        string directory,
        string source,
        SunriseModSwitches switches,
        List<SunriseLocalMod> mods)
    {
        IEnumerable<string> entries;
        try
        {
            if (!Directory.Exists(directory))
                return;
            entries = Directory.EnumerateFileSystemEntries(directory)
                .OrderBy(entry => entry, StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            string manifestText;
            string file;
            string fallbackId;
            try
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    var manifestPath = Path.Combine(entry, "sunrise-mod.toml");
                    if (!File.Exists(manifestPath))
                        continue;
                    manifestText = File.ReadAllText(manifestPath);
                    file = Path.GetFileName(entry);
                    fallbackId = "file:" + source + "/" + file;
                }
                else
                {
                    if (!string.Equals(
                            Path.GetExtension(entry), ".smod", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    manifestText = ReadArchiveManifest(entry) ?? string.Empty;
                    file = Path.GetFileName(entry);
                    fallbackId = "file:" + source + "/" + file;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (TryParseManifest(manifestText, out var manifest))
            {
                var enabled = switches.Disabled.Contains(manifest.Id)
                    ? false
                    : switches.Enabled.Contains(manifest.Id)
                        || manifest.DefaultEnabled;
                mods.Add(new SunriseLocalMod(
                    manifest.Id,
                    manifest.Id,
                    manifest.Name,
                    manifest.Version,
                    source,
                    file,
                    manifest.Dependencies,
                    manifest.DefaultEnabled,
                    enabled,
                    true,
                    manifest.Side));
                continue;
            }

            // The game refuses an unreadable manifest; the launcher still shows the file so a
            // person can find and fix it. It has no id to switch, so it is never enabled here.
            var stem = Path.GetFileNameWithoutExtension(file);
            mods.Add(new SunriseLocalMod(
                fallbackId,
                null,
                stem,
                null,
                source,
                file,
                [],
                false,
                false,
                false,
                null));
        }
    }

    private static string? ReadArchiveManifest(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.GetEntry("sunrise-mod.toml");
            if (entry is null || entry.Length > MaximumManifestBytes)
                return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string StripComment(string line)
    {
        char? quote = null;
        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];
            if (quote is null)
            {
                if (character is '"' or '\'')
                    quote = character;
                else if (character == '#')
                    return line[..index];
            }
            else if (character == quote && (quote == '\'' || index == 0 || line[index - 1] != '\\'))
            {
                quote = null;
            }
        }

        return line;
    }

    private static string? AsString(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            return Regex.Unescape(value[1..^1]);
        }

        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'')
            return value[1..^1];
        return null;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2
            && ((value[0] == '"' && value[^1] == '"')
                || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1];
        }

        return value;
    }
}

/// <summary>The manifest fields a local content row needs.</summary>
public sealed record SunriseModManifest(
    string Id,
    string Name,
    string? Version,
    bool DefaultEnabled,
    string? Side,
    IReadOnlyList<string> Dependencies);
