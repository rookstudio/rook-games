namespace Re.Eco.HoYo;

/// <summary>Small path helpers shared by discovery and launcher probing. They only join paths; they
/// never create, normalize a missing root into existence or follow a reparse point.</summary>
internal static class HoYoPaths
{
    /// <summary>Combines a base folder with a descriptor-relative path written with <c>/</c>.</summary>
    public static string Under(string baseFolder, string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseFolder);
        ArgumentNullException.ThrowIfNull(relative);
        var parts = relative
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length == 0
            ? baseFolder
            : Path.Combine([baseFolder, .. parts]);
    }
}
