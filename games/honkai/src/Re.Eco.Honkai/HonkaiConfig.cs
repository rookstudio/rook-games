namespace Re.Eco.Honkai;

/// <summary>A tolerant reader for Honkai Impact 3rd's <c>config.ini</c>. Only the
/// <c>[General]</c> section is exposed; keys are case-insensitive, CRLF is accepted, quoted
/// values lose their quotes, duplicate keys keep the last value and a malformed line is skipped.
/// Version strings are kept exactly as written, including a two-part <c>x.y</c> value.</summary>
public sealed class HonkaiConfig
{
    private readonly Dictionary<string, string> _values;
    private readonly HashSet<string> _sections;

    private HonkaiConfig(
        Dictionary<string, string> values,
        HashSet<string> sections)
    {
        _values = values;
        _sections = sections;
    }

    /// <summary>Every key of the <c>[General]</c> section with the last value seen.</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>The raw <c>game_version</c>, or null when the key is absent.</summary>
    public string? GameVersion => Get("game_version");

    /// <summary>The raw <c>channel</c>, when present.</summary>
    public string? Channel => Get("channel");

    /// <summary>The raw <c>sub_channel</c>, when present.</summary>
    public string? SubChannel => Get("sub_channel");

    /// <summary>The raw <c>cps</c>, when present.</summary>
    public string? Cps => Get("cps");

    /// <summary>The raw <c>sdk_version</c>, when present.</summary>
    public string? SdkVersion => Get("sdk_version");

    /// <summary>Reads one case-insensitive <c>[General]</c> key, or null when it is absent.</summary>
    public string? Get(string key) =>
        !string.IsNullOrWhiteSpace(key) && _values.TryGetValue(key.Trim(), out var value)
            ? value
            : null;

    /// <summary>Whether the document declared a section with this name.</summary>
    public bool HasSection(string name) =>
        !string.IsNullOrWhiteSpace(name) && _sections.Contains(name.Trim());

    /// <summary>Parses INI text. It never throws for malformed content; such lines are skipped.</summary>
    public static HonkaiConfig Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inGeneral = false;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (line.Length == 0 || line[0] is ';' or '#')
                continue;

            if (line[0] == '[')
            {
                var close = line.IndexOf(']');
                if (close <= 1)
                {
                    inGeneral = false;
                    continue;
                }

                var section = line[1..close].Trim();
                if (section.Length == 0)
                {
                    inGeneral = false;
                    continue;
                }

                sections.Add(section);
                inGeneral = string.Equals(section, "General", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inGeneral)
                continue;

            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;

            var key = line[..equals].Trim();
            if (key.Length == 0)
                continue;

            var value = line[(equals + 1)..].Trim();
            if (value.Length >= 2
                && ((value[0] == '"' && value[^1] == '"')
                    || (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            // Duplicate keys keep the last value, matching how the game's own parser resolves them.
            values[key] = value;
        }

        return new HonkaiConfig(values, sections);
    }

    /// <summary>Reads a file with the tolerant parser; an IO failure becomes a message instead.</summary>
    public static bool TryReadFile(
        string path,
        out HonkaiConfig? config,
        out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            config = Parse(System.IO.File.ReadAllText(path));
            error = null;
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
        {
            config = null;
            error = $"'{path}' could not be read: {exception.Message}";
            return false;
        }
    }
}
