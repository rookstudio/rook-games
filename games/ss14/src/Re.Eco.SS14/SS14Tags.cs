namespace Re.Eco.SS14;

/// <summary>Standard SS14 server tags and the small parser every surface uses. Unknown tags stay
/// visible as plain tags; the recognized prefixes power region/language/role-play filters.</summary>
public static class SS14Tags
{
    /// <summary>The whitelist marker.</summary>
    public const string Whitelist = "whitelist";
    /// <summary>The eighteen-plus marker.</summary>
    public const string EighteenPlus = "18+";
    /// <summary>The region prefix.</summary>
    public const string RegionPrefix = "region:";
    /// <summary>The language prefix.</summary>
    public const string LanguagePrefix = "lang:";
    /// <summary>The role-play prefix.</summary>
    public const string RolePlayPrefix = "rp:";
    /// <summary>A tag telling clients not to infer anything else.</summary>
    public const string NoInfer = "no_tag_infer";

    /// <summary>Extracts a prefixed value, or null.</summary>
    public static string? Value(IEnumerable<string> tags, string prefix) =>
        tags.FirstOrDefault(tag => tag.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            is { } match
            ? match[prefix.Length..]
            : null;

    /// <summary>Whether the list contains the exact tag, case-insensitively.</summary>
    public static bool Has(IEnumerable<string> tags, string tag) =>
        tags.Any(value => string.Equals(value, tag, StringComparison.OrdinalIgnoreCase));
}
