using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Lists supported Minecraft and loader versions.</summary>
[Command("re.product/minecraft.version.list", Summary = "List Minecraft and loader versions",
    Examples = new[]
    {
        "rl minecraft version list",
        "rl minecraft version list --loader fabric",
        "rl minecraft version list --loader fabric --minecraft 1.21.1",
    })]
public sealed class VersionListCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionListInput>(service, "version.list");

/// <summary>Input for version listing.</summary>
public sealed record VersionListInput(
    [property: Option("--loader", help:
        "Loader whose versions to list: fabric, quilt, forge, neoforge or liteloader. Omit for "
        + "Minecraft versions.")]
    LoaderKind? Loader = null,
    [property: Option("--minecraft", help:
        "Only loader releases compatible with this Minecraft version; ignored for a vanilla list.")]
    string? Minecraft = null,
    [property: Flag("--unsupported", help:
        "Include versions this launcher does not support launching.")]
    bool IncludeUnsupported = false);

/// <summary>Shows one Minecraft or loader version.</summary>
[Command("re.product/minecraft.version.show", Summary = "Show a Minecraft or loader version",
    Examples = new[] { "rl minecraft version show 1.20.1" })]
public sealed class VersionShowCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionShowInput>(service, "version.show");

/// <summary>Input for showing a version.</summary>
public sealed record VersionShowInput(
    [property: Argument("version-id", help: "The version to show, e.g. 1.20.1.")] string Version,
    [property: Option("--loader", help:
        "Read the version from this loader's catalog: fabric, quilt, forge, neoforge or liteloader.")]
    LoaderKind? Loader = null);

/// <summary>Refreshes the governed version catalog.</summary>
[Command("re.product/minecraft.version.refresh", Summary = "Refresh the version catalog",
    Examples = new[] { "rl minecraft version refresh --allow-sources all" })]
public sealed class VersionRefreshCommand(IVersionOperations service)
    : ProductCommand<IVersionOperations, VersionRefreshInput>(service, "version.refresh");

/// <summary>Input for catalog refresh.</summary>
public sealed record VersionRefreshInput(
    [property: Option("--allow-sources", help:
        "Allow the network reads that refresh the catalog, by host prefix or 'all'. The refresh is "
        + "refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null);

/// <summary>Adds version catalog commands to a plugin.</summary>
public static class VersionCommandRegistration
{
    /// <summary>Registers the read-only commands backed by currently available operations.</summary>
    public static void AddAvailableVersionCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<VersionListCommand, VersionListInput, ProductCommandResult>();
        builder.AddCommand<VersionShowCommand, VersionShowInput, ProductCommandResult>();
    }

    /// <summary>Registers the complete version contract, including governed refresh.</summary>
    public static void AddVersionCommands(this IPluginBuilder builder)
    {
        builder.AddAvailableVersionCommands();
        builder.AddCommand<VersionRefreshCommand, VersionRefreshInput, ProductCommandResult>();
    }
}
