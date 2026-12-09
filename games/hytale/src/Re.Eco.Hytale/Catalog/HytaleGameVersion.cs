using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Re.Eco.Hytale;

/// <summary>How catalog version declarations relate to the instance's own Hytale build.</summary>
public enum HytaleCompatibility
{
    /// <summary>The instance or the declaration did not carry a comparable version.</summary>
    Unknown,

    /// <summary>The declaration names the instance's major.minor line.</summary>
    Compatible,

    /// <summary>The declaration names a different major.minor line.</summary>
    Incompatible,
}

/// <summary>Reads the game version an instance runs and compares catalog declarations against it.
/// Only the major.minor line is compared: a mod built for <c>0.7.3</c> is assumed to work on the
/// rest of <c>0.7.x</c>, while an unknown instance version never becomes a refusal.</summary>
public static class HytaleGameVersion
{
    private const long MaxManifestBytes = 64 * 1024;

    private static readonly Regex Leading = new(
        @"^\s*v?(\d+)\.(\d+)",
        RegexOptions.CultureInvariant);

    /// <summary>Detects the version from the instance's server manifest, then its recorded
    /// version name, then its build number.</summary>
    public static string? Detect(HytaleInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var manifest = ReadServerManifest(instance.GameDirectory);
        if (manifest is not null)
            return manifest;
        if (!string.IsNullOrWhiteSpace(instance.VersionName))
            return instance.VersionName.Trim();
        return string.IsNullOrWhiteSpace(instance.Build) ? null : instance.Build.Trim();
    }

    /// <summary>Compares a detected instance version with the versions a file declares.</summary>
    public static HytaleCompatibility Evaluate(
        string? instanceVersion,
        IReadOnlyList<string> declared)
    {
        ArgumentNullException.ThrowIfNull(declared);
        var instance = Parse(instanceVersion);
        if (instance is null)
            return HytaleCompatibility.Unknown;
        if (declared.Count == 0)
            return HytaleCompatibility.Compatible;

        var compared = false;
        foreach (var value in declared)
        {
            var parsed = Parse(value);
            if (parsed is null)
                continue;
            compared = true;
            if (parsed.Value == instance.Value)
                return HytaleCompatibility.Compatible;
        }

        return compared ? HytaleCompatibility.Incompatible : HytaleCompatibility.Unknown;
    }

    /// <summary>Parses the major.minor pair of a version-like string, ignoring a prefix, a suffix
    /// or a build hash.</summary>
    internal static (int Major, int Minor)? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var match = Leading.Match(value);
        if (!match.Success)
            return null;
        return int.TryParse(match.Groups[1].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var major)
            && int.TryParse(match.Groups[2].Value, NumberStyles.None,
                CultureInfo.InvariantCulture, out var minor)
            ? (major, minor)
            : null;
    }

    private static string? ReadServerManifest(string gameDirectory)
    {
        try
        {
            var jar = Path.Combine(gameDirectory, "Server", "HytaleServer.jar");
            if (!File.Exists(jar))
                return null;
            using var archive = ZipFile.OpenRead(jar);
            var entry = archive.Entries.FirstOrDefault(candidate => string.Equals(
                candidate.FullName.Trim('/'),
                "META-INF/MANIFEST.MF",
                StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > MaxManifestBytes)
                return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return ImplementationVersion(reader.ReadToEnd());
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ImplementationVersion(string manifest)
    {
        var lines = manifest.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (!line.StartsWith("Implementation-Version:", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = new StringBuilder(line["Implementation-Version:".Length..].Trim());
            while (index + 1 < lines.Length && lines[index + 1].StartsWith(' '))
                value.Append(lines[++index].Trim());
            var text = value.ToString().Trim();
            return text.Length == 0 ? null : text;
        }

        return null;
    }
}
