using Re.Abi;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Catalog;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Shipping read-only version commands backed by one Minecraft plugin.</summary>
internal sealed class VersionProductPlugin(MinecraftPlugin minecraft) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.version");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IVersionOperations>(_ =>
            new VersionOperationsAdapter(minecraft.CreateVersionCatalog()));
        builder.AddCommandsFromAssembly(
            typeof(VersionProductPlugin).Assembly, typeof(IVersionOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Adapts metadata-only Minecraft catalog reads to product command results.</summary>
internal sealed class VersionOperationsAdapter(IMinecraftVersionCatalog catalog) : IVersionOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("version.list", VersionListInput value) => await ListAsync(value, ct),
                ("version.show", VersionShowInput value) => await ShowAsync(value, ct),
                ("version.refresh", VersionRefreshInput value) => await RefreshAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Version operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        VersionListInput input,
        CancellationToken ct)
    {
        if (input.Loader is null)
        {
            var versions = await catalog.ListVersionsAsync(ct).ConfigureAwait(false);
            return VersionList(versions, input.IncludeUnsupported);
        }

        var loader = LoaderToken(input.Loader.Value);

        var matches = (await catalog.ListLoaderVersionsAsync(
                loader, input.Minecraft, ct).ConfigureAwait(false))
            .Select(match => new CompatibleLoader(match.MinecraftCompatibility, match.Loader))
            .ToList();

        if (matches.Count == 0)
            return ProductCommandResult.Failure(
                $"Loader '{loader}' has no catalog entries compatible with available Minecraft versions.");
        if (!input.IncludeUnsupported && matches.All(match => !match.Entry.Supported))
            return ProductCommandResult.Failure(
                $"Loader '{loader}' is unsupported; re-run with --unsupported to inspect known metadata.");

        var visible = input.IncludeUnsupported
            ? matches
            : matches.Where(match => match.Entry.Supported).ToList();
        var fields = visible.Select(match => new ResultField(
            $"{DisplayLoader(match.Entry.Loader)} {match.Entry.Version}",
            $"Minecraft {Compatibility(match.Compatibility)}; {Summary(match.Entry)}")).ToArray();
        // The table title already names the loader, so a per-row Loader column would only repeat it;
        // the columns carry what actually varies down the list.
        // A leading dot flags the recommended build, the version type is coloured (a release reads
        // green, a snapshot amber), and support stays a positive/warning word -- the same signals a
        // person picks a version by.
        var view = ProductPresentation.Table(
            $"{DisplayLoader(loader)} versions",
            [" ", "Version", "Minecraft", "Type", "Support"],
            visible.Select(match => new[]
            {
                RecommendedCell(match.Entry.Recommended),
                ProductPresentation.Cell(
                    match.Entry.Version, match.Entry.Recommended ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(Compatibility(match.Compatibility), Emphasis.Muted),
                TypeCell(match.Entry.ReleaseType),
                SupportCell(match.Entry.Supported),
            }));
        var data = new LauncherLoaderVersionList(
            loader,
            input.Minecraft,
            visible.Select(View).ToArray());
        return new RichProductResult(true, fields, view, data);
    }

    private static ProductCommandResult VersionList(
        IReadOnlyList<MinecraftVersionInfo> versions,
        bool includeUnsupported)
    {
        var visible = versions.Where(version => includeUnsupported || version.Supported).ToArray();
        if (visible.Length == 0)
            return ProductCommandResult.Failure("No supported Minecraft versions are available.");

        var fields = visible.Select(version => new ResultField(
            $"Vanilla {version.Version}", Summary(version))).ToArray();
        var view = ProductPresentation.Table(
            "Minecraft versions",
            [" ", "Version", "Type", "Support"],
            visible.Select(version => new[]
            {
                RecommendedCell(version.Recommended),
                ProductPresentation.Cell(
                    version.Version, version.Recommended ? Emphasis.Accent : Emphasis.Neutral),
                TypeCell(version.ReleaseType),
                SupportCell(version.Supported),
            }));
        return new RichProductResult(
            true, fields, view,
            new LauncherVersionList(visible.Select(View).ToArray()));
    }

    private static PresentedValue SupportCell(bool supported) => supported
        ? ProductPresentation.Cell("supported", Emphasis.Positive)
        : ProductPresentation.Cell("unsupported", Emphasis.Warning);

    // A leading dot in accent flags the recommended build so the eye lands on it; every other row
    // carries a blank cell in that column.
    private static PresentedValue RecommendedCell(bool recommended) =>
        ProductPresentation.Cell(recommended ? "\u25cf" : " ", Emphasis.Accent);

    // Colour a version's release type so a scan of a long list reads at a glance: a stable release
    // is positive green, a snapshot or pre-release an amber caveat, an old alpha/beta muted, and an
    // unrecognised type stays neutral rather than mislabelled.
    private static PresentedValue TypeCell(string? releaseType)
    {
        var type = releaseType ?? "unknown";
        var emphasis = type.ToLowerInvariant() switch
        {
            "release" or "stable" => Emphasis.Positive,
            "snapshot" or "beta" or "pre-release" or "prerelease" or "rc" => Emphasis.Warning,
            "old_beta" or "old_alpha" or "alpha" or "experimental" => Emphasis.Muted,
            _ => Emphasis.Neutral,
        };
        return ProductPresentation.Cell(type, emphasis);
    }

    private async Task<ProductCommandResult> ShowAsync(
        VersionShowInput input,
        CancellationToken ct)
    {
        if (input.Loader is null)
        {
            var versions = await catalog.ListVersionsAsync(ct).ConfigureAwait(false);
            var version = versions.FirstOrDefault(candidate =>
                string.Equals(candidate.Version, input.Version, StringComparison.Ordinal));
            return version is null
                ? ProductCommandResult.Failure(
                    $"Minecraft version '{input.Version}' is not present in the catalog.")
                : VersionDetails(version);
        }

        var loader = LoaderToken(input.Loader.Value);

        var matches = (await catalog.ListLoaderVersionsAsync(
                loader, minecraftVersion: null, ct).ConfigureAwait(false))
            .Where(match => string.Equals(
                match.Loader.Version, input.Version, StringComparison.Ordinal))
            .Select(match => new CompatibleLoader(match.MinecraftCompatibility, match.Loader))
            .ToList();

        if (matches.Count == 0)
            return ProductCommandResult.Failure(
                $"{DisplayLoader(loader)} version '{input.Version}' is not present in the catalog.");

        var entry = matches[0].Entry;
        var fields = new[]
        {
            new ResultField("Loader", DisplayLoader(entry.Loader)),
            new ResultField("Version", entry.Version),
            new ResultField("Minecraft", Compatibility(matches[0].Compatibility)),
            new ResultField("Name", entry.Name),
            new ResultField("Release type", entry.ReleaseType),
            new ResultField("Release time", entry.ReleaseTime),
            new ResultField("Recommended", YesNo(entry.Recommended)),
            new ResultField("Supported", YesNo(entry.Supported)),
        };
        return new RichProductResult(
            true, fields,
            ProductPresentation.Panel($"{DisplayLoader(entry.Loader)} {entry.Version}", fields),
            new MinecraftVersionShowView("loader", Vanilla: null, View(matches[0])));
    }

    private async Task<ProductCommandResult> RefreshAsync(
        VersionRefreshInput input,
        CancellationToken ct)
    {
        // Refresh reaches the metadata source over the network, so it is gated by the same explicit
        // source consent an install is. There is nothing to plan and no broker to enforce it here —
        // this is a raw metadata read — so the gate is stated at the surface: no consent, no fetch.
        if (!HasSourceConsent(input.AllowSources))
            return ProductCommandResult.Failure(
                "Refreshing the version catalog reads Mojang's and the loader meta-repository's "
                + "manifests over the network; re-run with --allow-sources all (or the metadata host "
                + "prefixes) to permit it.");

        var result = await catalog.RefreshAsync(ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Versions", result.VersionCount.ToString()),
            new ResultField(
                "Catalog",
                result.CatalogStored
                    ? $"stored as the governed catalog that version list reads (refreshed {result.RefreshedUtc})"
                    : "not stored; version list reads the source live in this build"),
            new ResultField(
                "Index cache",
                result.IndexCacheCleared
                    ? "cleared; the next install or launch revalidates against the source"
                    : "not present or unwritable; the next operation revalidates on its own lifetime"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Catalog refresh", fields),
            new MinecraftVersionRefreshView(
                result.VersionCount,
                result.CatalogStored,
                result.RefreshedUtc,
                result.IndexCacheCleared));
    }

    // "all", or at least one named prefix. Empty or whitespace is no consent. Mirrors the parse
    // every other consenting product command uses so the flag reads the same everywhere.
    private static bool HasSourceConsent(string? allowSources) =>
        (allowSources ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Length > 0;

    private static ProductCommandResult VersionDetails(MinecraftVersionInfo entry)
    {
        var fields = new[]
        {
            new ResultField("Profile", "Vanilla"),
            new ResultField("Version", entry.Version),
            new ResultField("Name", entry.Name),
            new ResultField("Release type", entry.ReleaseType),
            new ResultField("Release time", entry.ReleaseTime),
            new ResultField("Recommended", YesNo(entry.Recommended)),
            new ResultField("Supported", YesNo(entry.Supported)),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Vanilla {entry.Version}", fields),
            new MinecraftVersionShowView("vanilla", View(entry), Loader: null));
    }

    private static LauncherVersionView View(MinecraftVersionInfo entry) =>
        new(
            entry.Version,
            entry.Name,
            entry.ReleaseType,
            entry.ReleaseTime,
            entry.Recommended,
            entry.Supported);

    private static LauncherLoaderVersionView View(CompatibleLoader match) =>
        new(
            match.Entry.Loader,
            match.Entry.Uid,
            match.Entry.Version,
            match.Entry.Name,
            match.Entry.ReleaseType,
            match.Entry.ReleaseTime,
            match.Compatibility,
            match.Entry.Recommended,
            match.Entry.Supported);

    private static string Summary(MinecraftVersionInfo entry) =>
        $"{entry.ReleaseType ?? "unknown type"}; {Support(entry.Supported)}"
        + (entry.Recommended ? "; recommended" : string.Empty);

    private static string Summary(MinecraftLoaderInfo entry) =>
        $"{entry.ReleaseType ?? "unknown type"}; {Support(entry.Supported)}"
        + (entry.Recommended ? "; recommended" : string.Empty);

    private static string Support(bool supported) => supported ? "supported" : "unsupported";

    private static string Compatibility(string value) =>
        string.Equals(value, "all", StringComparison.Ordinal) ? "all versions" : value;

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string DisplayLoader(string loader) => loader switch
    {
        "fabric" => "Fabric",
        "forge" => "Forge",
        "neoforge" => "NeoForge",
        "quilt" => "Quilt",
        "liteloader" => "LiteLoader",
        _ => loader,
    };

    /// <summary>The catalog token for a loader family. The surface validated the value into a
    /// <see cref="LoaderKind"/> already, so this is a total map, not a parse.</summary>
    private static string LoaderToken(LoaderKind loader) => loader switch
    {
        LoaderKind.Forge => "forge",
        LoaderKind.NeoForge => "neoforge",
        LoaderKind.Quilt => "quilt",
        LoaderKind.LiteLoader => "liteloader",
        _ => "fabric",
    };

    private sealed record CompatibleLoader(string Compatibility, MinecraftLoaderInfo Entry);
}
