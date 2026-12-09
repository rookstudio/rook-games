using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Re.Eco.Hytale;

/// <summary>One root <c>manifest.json</c> read from a Hytale mod archive. The reader is internal:
/// it exists so the installer can validate an archive and check required dependencies, not as a
/// second public mod surface.</summary>
internal sealed record HytaleArchiveManifest(
    string? Group,
    string? Name,
    string? Version,
    IReadOnlyDictionary<string, string> Dependencies,
    IReadOnlyDictionary<string, string> OptionalDependencies)
{
    /// <summary>The manifest id, <c>Group:Name</c>, when both parts exist.</summary>
    internal string? Id => string.IsNullOrWhiteSpace(Group)
        ? NullIfEmpty(Name)
        : string.IsNullOrWhiteSpace(Name)
            ? NullIfEmpty(Group)
            : $"{Group}:{Name}";

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>Reads the root manifest from a `.jar` or `.zip` mod archive with the same bounded,
/// case-insensitive rules the local mod listing already uses.</summary>
internal static class HytaleModArchive
{
    internal const long MaxManifestBytes = 1024 * 1024;

    /// <summary>Reads the archive's root manifest, or null when the file is not a readable
    /// archive or has no root manifest.</summary>
    internal static HytaleArchiveManifest? TryRead(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entry = archive.Entries.FirstOrDefault(candidate => string.Equals(
                candidate.FullName.Trim('/'),
                "manifest.json",
                StringComparison.OrdinalIgnoreCase));
            if (entry is null || entry.Length > MaxManifestBytes)
                return null;
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads a folder mod's own manifest.json with the same bounds.</summary>
    internal static HytaleArchiveManifest? TryReadDirectory(string directory)
    {
        try
        {
            var file = Directory.EnumerateFiles(
                    directory, "*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(candidate => string.Equals(
                    Path.GetFileName(candidate),
                    "manifest.json",
                    StringComparison.OrdinalIgnoreCase));
            if (file is null || new FileInfo(file).Length > MaxManifestBytes)
                return null;
            return Parse(File.ReadAllText(file));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException)
        {
            return null;
        }
    }

    private static HytaleArchiveManifest? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        return new HytaleArchiveManifest(
            String(root, "Group"),
            String(root, "Name"),
            String(root, "Version"),
            Map(root, "Dependencies"),
            Map(root, "OptionalDependencies"));
    }

    private static IReadOnlyDictionary<string, string> Map(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in property.Value.EnumerateObject())
            {
                var value = item.Value.ValueKind == JsonValueKind.String
                    ? item.Value.GetString() ?? string.Empty
                    : item.Value.GetRawText();
                map[item.Name] = value;
            }

            return map;
        }

        return new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private static string? String(JsonElement element, string name)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                var value = property.Value.GetString()?.Trim();
                return string.IsNullOrEmpty(value) ? null : value;
            }
        }

        return null;
    }
}
