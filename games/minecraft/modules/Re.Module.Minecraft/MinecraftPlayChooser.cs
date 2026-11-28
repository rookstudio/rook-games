using Re.Abi;
using Re.Module.Minecraft;
using Re.Eco.Minecraft.Catalog;

namespace Re.Module.Minecraft;

/// <summary>The interactive choices <c>rl minecraft play</c> asks for when it has to create an
/// instance. The helpers read the governed/live catalog, keep the list bounded, put the recommended
/// entry first, and fall back to a typed value when the catalog cannot be read. They never create an
/// instance or touch the network themselves.</summary>
internal static class MinecraftPlayChooser
{
    /// <summary>How many catalog rows one prompt offers before the typed-value escape hatch.</summary>
    internal const int MaximumChoices = 10;

    private const string Other = "Other (type a version)";

    private static readonly (LoaderKind Kind, string Label)[] Loaders =
    [
        (LoaderKind.Fabric, "Fabric"),
        (LoaderKind.Quilt, "Quilt"),
        (LoaderKind.Forge, "Forge"),
        (LoaderKind.NeoForge, "NeoForge"),
        (LoaderKind.LiteLoader, "LiteLoader"),
    ];

    /// <summary>Asks for a Minecraft version. Null means the catalog had no usable version or the
    /// typed value did not match a supported one; the caller turns that into a refusal.</summary>
    public static async Task<string?> ChooseVersionAsync(
        IPrompt prompt,
        Func<IMinecraftVersionCatalog>? catalog,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var versions = await ReadVersionsAsync(catalog, ct).ConfigureAwait(false);
        if (versions is null || versions.Count == 0)
            return await AskAsync(prompt, "Minecraft version", null, ct).ConfigureAwait(false);

        var supported = versions.Where(version => version.Supported).ToArray();
        if (supported.Length == 0)
            return null;

        var recommended = RecommendedVersion(supported);
        var ordered = supported
            .OrderByDescending(version => string.Equals(
                version.Version, recommended, StringComparison.Ordinal))
            .ThenByDescending(version => string.Equals(
                version.ReleaseType, "release", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(version => version.ReleaseTime ?? string.Empty, StringComparer.Ordinal)
            .Take(MaximumChoices)
            .ToArray();
        var options = ordered
            .Select(version => version.Version
                + (string.Equals(version.Version, recommended, StringComparison.Ordinal)
                    ? " (recommended)"
                    : string.Empty))
            .Append(Other)
            .ToArray();

        var selected = await SelectAsync(prompt, "Minecraft version", options, ct)
            .ConfigureAwait(false);
        if (selected is null)
            return ordered[0].Version;
        if (selected == ordered.Length)
        {
            var typed = await AskAsync(
                prompt, "Minecraft version", ordered[0].Version, ct).ConfigureAwait(false);
            return MatchVersion(supported, typed);
        }

        return ordered[selected.Value].Version;
    }

    /// <summary>Asks for a loader family. Null means vanilla (no loader).</summary>
    public static async Task<LoaderKind?> ChooseLoaderAsync(
        IPrompt prompt,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var options = new[] { "vanilla (no loader)" }
            .Concat(Loaders.Select(loader => loader.Label))
            .ToArray();
        var selected = await SelectAsync(prompt, "Mod loader", options, ct).ConfigureAwait(false);
        if (selected is null or 0)
            return null;
        return Loaders[selected.Value - 1].Kind;
    }

    /// <summary>Asks for a loader release compatible with one Minecraft version. Null means the
    /// catalog had no compatible supported release or the typed value did not match one.</summary>
    public static async Task<string?> ChooseLoaderVersionAsync(
        IPrompt prompt,
        Func<IMinecraftVersionCatalog>? catalog,
        LoaderKind loader,
        string minecraftVersion,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        var name = loader.ToString();
        var matches = await ReadLoaderVersionsAsync(
            catalog, loader.ToString().ToLowerInvariant(), minecraftVersion, ct).ConfigureAwait(false);
        if (matches is null || matches.Count == 0)
            return await AskAsync(prompt, $"{name} version", null, ct).ConfigureAwait(false);

        var supported = matches.Where(match => match.Loader.Supported).ToArray();
        if (supported.Length == 0)
            return null;

        var recommended = supported
            .FirstOrDefault(match => match.Loader.Recommended)?.Loader.Version
            ?? supported[0].Loader.Version;
        var ordered = supported
            .OrderByDescending(match => string.Equals(
                match.Loader.Version, recommended, StringComparison.Ordinal))
            .ThenByDescending(match => match.Loader.ReleaseTime ?? string.Empty, StringComparer.Ordinal)
            .Take(MaximumChoices)
            .ToArray();
        var options = ordered
            .Select(match => $"{match.Loader.Version} ({match.MinecraftCompatibility})"
                + (string.Equals(match.Loader.Version, recommended, StringComparison.Ordinal)
                    ? " (recommended)"
                    : string.Empty))
            .Append(Other)
            .ToArray();

        var selected = await SelectAsync(prompt, $"{name} version", options, ct)
            .ConfigureAwait(false);
        if (selected is null)
            return ordered[0].Loader.Version;
        if (selected == ordered.Length)
        {
            var typed = await AskAsync(
                prompt, $"{name} version", ordered[0].Loader.Version, ct).ConfigureAwait(false);
            return MatchLoaderVersion(supported, typed);
        }

        return ordered[selected.Value].Loader.Version;
    }

    private static async Task<IReadOnlyList<MinecraftVersionInfo>?> ReadVersionsAsync(
        Func<IMinecraftVersionCatalog>? catalog,
        CancellationToken ct)
    {
        if (catalog is null)
            return null;
        try
        {
            return await catalog().ListVersionsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<MinecraftLoaderReleaseInfo>?> ReadLoaderVersionsAsync(
        Func<IMinecraftVersionCatalog>? catalog,
        string loader,
        string minecraftVersion,
        CancellationToken ct)
    {
        if (catalog is null)
            return null;
        try
        {
            return await catalog()
                .ListLoaderVersionsAsync(loader, minecraftVersion, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string RecommendedVersion(IReadOnlyList<MinecraftVersionInfo> supported)
    {
        var ordered = supported
            .OrderByDescending(version => version.ReleaseTime ?? string.Empty, StringComparer.Ordinal)
            .ToArray();
        return ordered.FirstOrDefault(version => version.Recommended)?.Version
            ?? ordered.FirstOrDefault(version => string.Equals(
                version.ReleaseType, "release", StringComparison.OrdinalIgnoreCase))?.Version
            ?? ordered[0].Version;
    }

    private static string? MatchVersion(
        IReadOnlyList<MinecraftVersionInfo> supported,
        string? typed) =>
        string.IsNullOrWhiteSpace(typed)
            ? null
            : supported.FirstOrDefault(version => string.Equals(
                version.Version, typed.Trim(), StringComparison.OrdinalIgnoreCase))?.Version;

    private static string? MatchLoaderVersion(
        IReadOnlyList<MinecraftLoaderReleaseInfo> supported,
        string? typed) =>
        string.IsNullOrWhiteSpace(typed)
            ? null
            : supported.FirstOrDefault(match => string.Equals(
                match.Loader.Version, typed.Trim(), StringComparison.OrdinalIgnoreCase))
                ?.Loader.Version;

    private static async Task<int?> SelectAsync(
        IPrompt prompt,
        string label,
        IReadOnlyList<string> options,
        CancellationToken ct)
    {
        try
        {
            return await prompt.SelectAsync(label, options, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task<string?> AskAsync(
        IPrompt prompt,
        string label,
        string? defaultValue,
        CancellationToken ct)
    {
        try
        {
            var answer = await prompt.AskAsync(label, defaultValue, ct).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(answer) ? null : answer.Trim();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}
