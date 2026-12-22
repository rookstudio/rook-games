using Re.Abi;
using Re.Contracts.Commands;
using System.Globalization;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using ReLib.Meta.Abstractions;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The instance component graph: the game and loader roots plus every ordered and
/// optionally disabled pin, including local jar components.</summary>
internal interface IComponentOperations : IProductOperations;

/// <summary>Lists every component that makes up an instance.</summary>
[Payload(typeof(MinecraftComponentListView))]
[Command("re.product/minecraft.component.list", Summary = "List instance components",
    Description =
        "List the base game and loader roots and every user-pinned component in merge order. A "
        + "disabled pin is shown but does not contribute to the resolved graph. Local components "
        + "name the jar inside the instance that is placed on the launch classpath.",
    Examples = new[]
    {
        "rl minecraft component list",
        "rl minecraft component list --instance MyPack",
    })]
internal sealed class ComponentListCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentListInput>(service, "component.list");

/// <summary>Input for listing components.</summary>
public sealed record ComponentListInput(
    [property: Option("--instance", help:
        "Instance whose components to read (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Pins one metadata component on an instance.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.add", Summary = "Pin a metadata component",
    Description =
        "Pin an exact metadata component, such as org.lwjgl3, on an instance. The selected version "
        + "wins over a dependency's exact pin on the same uid, and its component order decides "
        + "which group:artifact library version survives the merge. The metadata source must serve "
        + "the version.",
    Examples = new[]
    {
        "rl minecraft component add org.lwjgl3 3.3.5",
        "rl minecraft component add org.lwjgl3 3.3.5 --order 30 --instance MyPack",
    })]
internal sealed class ComponentAddCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentAddInput>(service, "component.add");

/// <summary>Input for pinning a metadata component.</summary>
public sealed record ComponentAddInput(
    [property: Argument("uid", help: "Component uid, e.g. org.lwjgl3.")]
    string Uid,
    [property: Argument("component-version", help: "Exact component version.")]
    string Version,
    [property: Option("--name", help: "Display name override.")]
    string? Name = null,
    [property: Option("--order", help:
        "Merge order; higher wins a group:artifact library collision (default 20).")]
    int? Order = null,
    [property: Option("--instance", help: "Instance to pin the component on; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Copies a jar into the instance and pins it as a local component.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.add-local", Summary = "Add a local jar component",
    Description =
        "Copy a jar into the instance's patches/ directory and pin it as a local component. The jar "
        + "joins the launch classpath; --tweak-class emits a LaunchWrapper tweaker (legacy OptiFine "
        + "uses optifine.OptiFineTweaker), and --main-class replaces the launch target. Adding the "
        + "same bytes again updates the same digest-derived component.",
    Examples = new[]
    {
        "rl minecraft component add-local ./OptiFine_1.12.2_HD_U_G5.jar --tweak-class optifine.OptiFineTweaker",
        "rl minecraft component add-local ./patch.jar --name LegacyPatch --order 25",
    })]
internal sealed class ComponentAddLocalCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentAddLocalInput>(service, "component.add-local");

/// <summary>Input for adding a local jar component.</summary>
public sealed record ComponentAddLocalInput(
    [property: Argument("path", help: "Path to the jar to copy into the instance.",
        Control = ParamControl.File)]
    string Path,
    [property: Option("--uid", help:
        "Local component id; must start with 'local.' and defaults to a digest-derived id.")]
    string? Uid = null,
    [property: Option("--name", help: "Display name; defaults to the jar file name.")]
    string? Name = null,
    [property: Option("--order", help:
        "Merge order; higher wins a group:artifact library collision (default 20).")]
    int? Order = null,
    [property: Option("--main-class", help: "Java main class override contributed by this jar.")]
    string? MainClass = null,
    [property: Option("--tweak-class", help: "LaunchWrapper tweaker class (one --tweakClass value).")]
    string? Tweaker = null,
    [property: Option("--jvm-args", help:
        "Whitespace-separated JVM argument tokens contributed by this component.")]
    string? JvmArguments = null,
    [property: Option("--instance", help: "Instance to add the component to; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Removes a user-pinned component.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.remove", Summary = "Remove a pinned component",
    Description =
        "Remove a user-pinned component from an instance. Base game and loader roots cannot be "
        + "removed here. A local component's jar is left in patches/ as a user file.",
    Examples = new[]
    {
        "rl minecraft component remove org.lwjgl3",
        "rl minecraft component remove local.0123456789abcdef --instance MyPack",
    })]
internal sealed class ComponentRemoveCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentRemoveInput>(service, "component.remove");

/// <summary>Input for removing a component.</summary>
public sealed record ComponentRemoveInput(
    [property: Argument("uid", help: "Component uid to remove.")]
    string Uid,
    [property: Option("--instance", help: "Instance that owns the component; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Enables or disables a pinned component.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.enable", Summary = "Enable a pinned component",
    Description = "Enable a pinned component so the next plan and launch include it.",
    Examples = new[] { "rl minecraft component enable org.lwjgl3" })]
internal sealed class ComponentEnableCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentToggleInput>(service, "component.enable");

/// <summary>Disables a pinned component.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.disable", Summary = "Disable a pinned component",
    Description =
        "Disable a pinned component without deleting its version. The next plan resolves without "
        + "it; enabling it again restores the same pin.",
    Examples = new[] { "rl minecraft component disable org.lwjgl3" })]
internal sealed class ComponentDisableCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentToggleInput>(service, "component.disable");

/// <summary>Input for enabling or disabling a component.</summary>
public sealed record ComponentToggleInput(
    [property: Argument("uid", help: "Component uid.")]
    string Uid,
    [property: Option("--instance", help: "Instance that owns the component; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Changes the merge order of one pinned component.</summary>
[Payload(typeof(MinecraftComponentChangeView))]
[Command("re.product/minecraft.component.order", Summary = "Set component merge order",
    Description =
        "Set a pinned component's merge order. Lower merges first; a higher order wins a "
        + "group:artifact library collision against the game and loaders.",
    Examples = new[] { "rl minecraft component order org.lwjgl3 30" })]
internal sealed class ComponentOrderCommand(IComponentOperations service)
    : ProductCommand<IComponentOperations, ComponentOrderInput>(service, "component.order");

/// <summary>Input for setting component order.</summary>
public sealed record ComponentOrderInput(
    [property: Argument("uid", help: "Component uid.")]
    string Uid,
    [property: Argument("order", help: "Merge order from -1000 to 1000.")]
    int Order,
    [property: Option("--instance", help: "Instance that owns the component; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>One row in the typed component listing.</summary>
internal sealed record MinecraftComponentView(
    string Uid,
    string Version,
    string Name,
    bool Enabled,
    int Order,
    string Source,
    bool Locked,
    string? Jar,
    string? MainClass,
    IReadOnlyList<string> Tweakers);

/// <summary>The complete component graph of one instance.</summary>
internal sealed record MinecraftComponentListView(
    string Instance,
    IReadOnlyList<MinecraftComponentView> Components);

/// <summary>The component one mutation added, changed or removed.</summary>
internal sealed record MinecraftComponentChangeView(
    string Instance,
    string Action,
    MinecraftComponentView Component,
    int Count);

internal sealed class ComponentProductPlugin(
    Func<MinecraftComponentService> serviceFactory,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.components");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IComponentOperations>(_ =>
            new ComponentOperationsAdapter(serviceFactory, selectedFiles, scratchDirectory));
        builder.AddCommandsFromAssembly(
            typeof(ComponentProductPlugin).Assembly, typeof(IComponentOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class ComponentOperationsAdapter(
    Func<MinecraftComponentService> serviceFactory,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IComponentOperations
{
    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(Path.GetDirectoryName(typeof(ComponentOperationsAdapter).Assembly.Location) ?? ".", ".rook-minecraft-scratch")
        : Path.GetFullPath(scratchDirectory);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            var service = serviceFactory();
            return (operation, input) switch
            {
                ("component.list", ComponentListInput value) => await ListAsync(service, value, ct),
                ("component.add", ComponentAddInput value) => await AddAsync(service, value, ct),
                ("component.add-local", ComponentAddLocalInput value) =>
                    await AddLocalAsync(service, value, ct),
                ("component.remove", ComponentRemoveInput value) =>
                    await RemoveAsync(service, value, ct),
                ("component.enable", ComponentToggleInput value) =>
                    await ToggleAsync(service, value, enabled: true, ct),
                ("component.disable", ComponentToggleInput value) =>
                    await ToggleAsync(service, value, enabled: false, ct),
                ("component.order", ComponentOrderInput value) =>
                    await OrderAsync(service, value, ct),
                _ => ProductCommandResult.Failure(
                    $"Component operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftComponentException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Refusal(
                MinecraftComponentService.NotFoundErrorCode, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private static async Task<ProductCommandResult> ListAsync(
        MinecraftComponentService service,
        ComponentListInput input,
        CancellationToken ct)
    {
        var (instance, components) = await service.ListAsync(input.Instance, ct);
        var rows = Rows(instance, components);
        var view = ProductPresentation.Table(
            $"Components of {instance.Id}",
            ["Uid", "Version", "Name", "Enabled", "Order", "Source"],
            rows.Select(row => new[]
            {
                ProductPresentation.Cell(row.Uid),
                ProductPresentation.Cell(row.Version, Emphasis.Muted),
                ProductPresentation.Cell(row.Name),
                row.Enabled
                    ? ProductPresentation.Cell("yes", Emphasis.Positive)
                    : ProductPresentation.Cell("no", Emphasis.Muted),
                ProductPresentation.Cell(row.Order.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(row.Source, Emphasis.Muted),
            }));
        var fields = rows.Select(row => new ResultField(
            row.Uid,
            $"{row.Version}; {row.Name}; {(row.Enabled ? "enabled" : "disabled")}; "
            + $"order {row.Order}; {row.Source}")).ToArray();
        return new RichProductResult(
            true, fields, view,
            new MinecraftComponentListView(instance.Id, rows));
    }

    private static async Task<ProductCommandResult> AddAsync(
        MinecraftComponentService service,
        ComponentAddInput input,
        CancellationToken ct)
    {
        var (instance, component) = await service.AddAsync(
            input.Instance, input.Uid, input.Version, input.Name, input.Order, ct);
        return Changed("pinned", instance, component);
    }

    private async Task<ProductCommandResult> AddLocalAsync(
        MinecraftComponentService service,
        ComponentAddLocalInput input,
        CancellationToken ct)
    {
        var source = Path.GetFullPath(input.Path);
        if (!File.Exists(source))
            throw new MinecraftComponentException(
                MinecraftComponentService.JarErrorCode, $"Jar '{source}' does not exist.");
        using var staged = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var (instance, component) = await service.AddLocalAsync(
            input.Instance, staged.Path, input.Uid, input.Name, input.Order,
            input.MainClass, input.Tweaker, input.JvmArguments, ct);
        return Changed("added", instance, component);
    }

    private static async Task<ProductCommandResult> RemoveAsync(
        MinecraftComponentService service,
        ComponentRemoveInput input,
        CancellationToken ct)
    {
        var (instance, component) = await service.RemoveAsync(input.Instance, input.Uid, ct);
        return Changed("removed", instance, component);
    }

    private static async Task<ProductCommandResult> ToggleAsync(
        MinecraftComponentService service,
        ComponentToggleInput input,
        bool enabled,
        CancellationToken ct)
    {
        var (instance, component) = await service.SetEnabledAsync(
            input.Instance, input.Uid, enabled, ct);
        return Changed(enabled ? "enabled" : "disabled", instance, component);
    }

    private static async Task<ProductCommandResult> OrderAsync(
        MinecraftComponentService service,
        ComponentOrderInput input,
        CancellationToken ct)
    {
        var (instance, component) = await service.SetOrderAsync(
            input.Instance, input.Uid, input.Order, ct);
        return Changed("ordered", instance, component);
    }

    private static ProductCommandResult Changed(
        string action,
        MinecraftInstance instance,
        MinecraftComponent component) =>
        Changed(action, instance, Row(component));

    private static ProductCommandResult Changed(
        string action,
        MinecraftInstance instance,
        MinecraftComponentView row)
    {
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Action", action),
            new ResultField("Component", row.Uid),
            new ResultField("Name", row.Name),
            new ResultField("Version", row.Version),
            new ResultField("Enabled", row.Enabled ? "yes" : "no"),
            new ResultField("Order", row.Order.ToString(CultureInfo.InvariantCulture)),
            new ResultField("Source", row.Source),
        };
        return new RichProductResult(
            true, fields,
            ProductPresentation.Panel($"Component {action}", fields),
            new MinecraftComponentChangeView(instance.Id, action, row, instance.Components.Count));
    }

    private static IReadOnlyList<MinecraftComponentView> Rows(
        MinecraftInstance instance,
        IReadOnlyList<MinecraftComponent> components)
    {
        var rows = new List<MinecraftComponentView>
        {
            new(
                WellKnownUids.Minecraft,
                instance.GameVersion,
                "Minecraft",
                true,
                -2,
                "game",
                true,
                null,
                null,
                []),
        };
        if (instance.Loader is { } loader)
        {
            rows.Add(new MinecraftComponentView(
                loader.Uid,
                loader.Version,
                LoaderName(loader.Uid),
                true,
                LoaderOrder(loader.Uid),
                "loader",
                true,
                null,
                null,
                []));
        }
        foreach (var component in components)
        {
            if (string.Equals(component.Uid, WellKnownUids.Minecraft, StringComparison.Ordinal))
                continue;
            rows.Add(Row(component));
        }
        return rows.OrderBy(row => row.Order).ThenBy(row => row.Uid, StringComparer.Ordinal).ToArray();
    }

    private static MinecraftComponentView Row(MinecraftComponent component) => new(
        component.Uid,
        component.Version,
        component.Name ?? component.Uid,
        component.Enabled,
        component.Order,
        component.Jar is null ? "metadata" : "local",
        false,
        component.Jar,
        component.MainClass,
        component.Tweakers);

    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric Loader",
        WellKnownUids.Quilt => "Quilt Loader",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };

    private static int LoaderOrder(string uid) => uid switch
    {
        WellKnownUids.Forge or WellKnownUids.NeoForge => 5,
        _ => 10,
    };
}
