namespace Re.Eco.Terraria;

/// <summary>The internal-name grammar tModLoader writes to enabled.json. It is deliberately a
/// name, never a path: separators, traversal spellings and control characters are refused before a
/// value can reach a file.</summary>
public static class TerrariaModName
{
    /// <summary>The maximum internal-name length accepted from a file or catalog.</summary>
    public const int MaximumLength = 128;

    /// <summary>Returns null when the name is safe, otherwise an actionable validation error.</summary>
    public static string? Validate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "The internal mod name is empty.";
        if (name.Length > MaximumLength)
            return $"The internal mod name exceeds {MaximumLength} characters.";
        if (name is "." or "..")
            return "The internal mod name is a directory traversal spelling.";
        if (name.Any(character => character is '/' or '\\' or '\0'
            || char.IsControl(character)))
        {
            return "The internal mod name contains a path separator or control character.";
        }
        if (!string.Equals(name, name.Trim(), StringComparison.Ordinal))
            return "The internal mod name has leading or trailing whitespace.";
        return null;
    }
}
