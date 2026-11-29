using System.Text.Json;

namespace Re.Eco.Terraria;

/// <summary>The one file tModLoader reads to decide which mods load. The launcher and the kernel
/// plan both render it through here, so a direct write and a journalled apply cannot produce
/// different bytes for the same enabled set.</summary>
internal static class TerrariaEnabledFile
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Drops names tModLoader could never load and puts the rest in the stable order every
    /// write uses: case-insensitive, first spelling wins.</summary>
    internal static string[] Normalize(IEnumerable<string> names) =>
        names
            .Where(name => TerrariaModName.Validate(name) is null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>The exact <c>enabled.json</c> bytes for an enabled set, with no trailing newline.</summary>
    internal static byte[] Render(IEnumerable<string> names) =>
        JsonSerializer.SerializeToUtf8Bytes(Normalize(names), Options);

    /// <summary>Reads <c>enabled.json</c>. A missing file is an empty set, tModLoader uses the same
    /// meaning on first launch; malformed JSON is also empty rather than a hard failure, because the
    /// game rewrites the file itself on exit.</summary>
    internal static async Task<HashSet<string>> ReadAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var stream = File.OpenRead(path);
            var names = await JsonSerializer
                .DeserializeAsync<string[]>(stream, cancellationToken: ct)
                .ConfigureAwait(false);
            return new HashSet<string>(Normalize(names ?? []), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }
}
