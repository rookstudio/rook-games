using System.IO.Compression;
using System.Text;
using Re.GameKit;

namespace Re.Eco.SS14;

/// <summary>One path/hash pair in a Robust content manifest.</summary>
public sealed record SS14ContentEntry(string Path, byte[] Hash)
{
    /// <summary>The canonical uppercase hex form.</summary>
    public string Hex => Convert.ToHexString(Hash);
}

/// <summary>A parsed <c>Robust Content Manifest 1</c> document and its Blake2b-256 digest.</summary>
public sealed record SS14ContentManifest(
    byte[] Hash,
    IReadOnlyList<SS14ContentEntry> Entries)
{
    /// <summary>The canonical hex digest.</summary>
    public string HashHex => Convert.ToHexString(Hash);
}

/// <summary>Parsing and generation of Robust content manifests and the module list in the game's
/// <c>manifest.yml</c>. The parser is deliberately strict about the header and exact digest but
/// tolerant about line endings, because a truncated manifest must never be installed.</summary>
public static class SS14ContentManifests
{
    /// <summary>The exact first line of a manifest.</summary>
    public const string Header = "Robust Content Manifest 1";

    /// <summary>Computes the Blake2b-256 protocol digest through the shared GameKit digest.</summary>
    public static byte[] Blake2b256(ReadOnlySpan<byte> data)
    {
        using var digest = ContentDigests.Create(ContentHashAlgorithms.Blake2b256);
        digest.Append(data);
        return Convert.FromHexString(digest.ComputeHex());
    }

    /// <summary>Reads and validates a manifest from bytes.</summary>
    public static SS14ContentManifest Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > 64 * 1024 * 1024)
            throw new SS14Exception("ss14.manifest-too-large", "The content manifest is too large.");
        var text = Encoding.UTF8.GetString(bytes);
        using var reader = new StringReader(text);
        var header = reader.ReadLine();
        if (!string.Equals(header?.TrimEnd('\r'), Header, StringComparison.Ordinal))
        {
            throw new SS14Exception(
                "ss14.manifest-header",
                "The content manifest does not start with the Robust header.");
        }
        var entries = new List<SS14ContentEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;
            var separator = line.IndexOf(' ');
            if (separator != 64)
            {
                throw new SS14Exception(
                    "ss14.manifest-line",
                    "A content manifest entry does not start with a 32-byte hex hash.");
            }
            byte[] hash;
            try
            {
                hash = Convert.FromHexString(line.AsSpan(0, 64));
            }
            catch (FormatException exception)
            {
                throw new SS14Exception(
                    "ss14.manifest-hash",
                    "A content manifest hash is not hexadecimal.",
                    exception);
            }
            var path = line[(separator + 1)..];
            if (path.Length == 0 || !SafePath(path))
            {
                throw new SS14Exception(
                    "ss14.manifest-path",
                    $"Content manifest path '{path}' is not a safe relative path.");
            }
            if (!seen.Add(path))
            {
                throw new SS14Exception(
                    "ss14.manifest-duplicate",
                    $"Content manifest path '{path}' appears twice.");
            }
            entries.Add(new SS14ContentEntry(path, hash));
        }
        return new SS14ContentManifest(SS14ContentManifests.Blake2b256(bytes), entries);
    }

    /// <summary>Generates the canonical manifest text from an ordered path/hash set and hashes it.
    /// This is the identity a zip-ingested content version gets.</summary>
    public static SS14ContentManifest Generate(IEnumerable<SS14ContentEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var ordered = entries
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .ToArray();
        var builder = new StringBuilder(Header).Append('\n');
        foreach (var entry in ordered)
            builder.Append(entry.Hex).Append(' ').Append(entry.Path).Append('\n');
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        return new SS14ContentManifest(SS14ContentManifests.Blake2b256(bytes), ordered);
    }

    /// <summary>Reads the optional module list from <c>manifest.yml</c> in a content zip. The full
    /// YAML parser is deliberately avoided: only the top-level <c>modules:</c> sequence is needed,
    /// and an unrelated YAML feature must not break a launch.</summary>
    public static IReadOnlyList<string> ReadModules(ZipArchive archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var entry = archive.GetEntry("manifest.yml")
            ?? archive.GetEntry("manifest.yaml");
        if (entry is null)
            return [];
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return ParseModules(reader);
    }

    /// <summary>Parses the top-level <c>modules:</c> sequence from a <c>manifest.yml</c> text.</summary>
    public static IReadOnlyList<string> ParseModules(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var modules = new List<string>();
        var inModules = false;
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.TrimStart().StartsWith('#'))
                continue;
            if (!char.IsWhiteSpace(line[0]))
            {
                inModules = line.TrimEnd().Equals("modules:", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inModules)
                continue;
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('-'))
                continue;
            var value = trimmed[1..].Trim().Trim('"', '\'');
            if (value.Length > 0)
                modules.Add(value);
        }
        return modules;
    }

    /// <summary>Parses a <c>manifest.yml</c> text.</summary>
    public static IReadOnlyList<string> ParseModules(string text)
    {
        using var reader = new StringReader(text);
        return ParseModules(reader);
    }

    /// <summary>Rejects absolute, parent-traversing and empty path components.</summary>
    public static bool SafePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.StartsWith('/')
            || path.StartsWith('\\')
            || path.Contains('\0'))
        {
            return false;
        }
        var parts = path.Split('/', '\\');
        return parts.All(part => part.Length > 0 && part is not "." and not "..");
    }
}
