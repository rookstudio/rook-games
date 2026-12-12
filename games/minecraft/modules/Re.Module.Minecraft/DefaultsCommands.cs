using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The launcher's durable defaults for newly created instances.</summary>
internal interface IDefaultsOperations : IProductOperations;

/// <summary>Shows the defaults a new instance inherits.</summary>
[Command("re.product/minecraft.defaults.show", Summary = "Show the default instance settings",
    PayloadType = "MinecraftDefaultsView",
    Description =
        "Show the launch defaults every new Minecraft instance starts from: memory, window, "
        + "fullscreen, extra JVM arguments and the Java policy. A value set explicitly on "
        + "'instance create' still wins for that instance.",
    Examples = new[] { "rl minecraft defaults show" })]
internal sealed class DefaultsShowCommand(IDefaultsOperations service)
    : ProductCommand<IDefaultsOperations, DefaultsShowInput>(service, "defaults.show");

/// <summary>Input for showing the defaults: it takes none.</summary>
public sealed record DefaultsShowInput();

/// <summary>Changes the defaults new instances inherit.</summary>
[Command("re.product/minecraft.defaults.set", Summary = "Set the default instance settings",
    PayloadType = "MinecraftDefaultsView",
    Description =
        "Change the launch defaults new instances inherit. Every value is optional and leaves the "
        + "current default untouched when omitted. Defaults cover memory, window size, fullscreen, "
        + "extra JVM arguments and the Java policy — never a server, hook, environment variable or "
        + "account, which stay per-instance.",
    Examples = new[]
    {
        "rl minecraft defaults set --max-memory 8192 --width 1280 --height 720",
        "rl minecraft defaults set --jvm-args \"-XX:+UseZGC\" --java managed",
    })]
internal sealed class DefaultsSetCommand(IDefaultsOperations service)
    : ProductCommand<IDefaultsOperations, DefaultsSetInput>(service, "defaults.set");

/// <summary>Input for changing the defaults. Omitted values keep their current default; the two
/// window-mode flags are mutually exclusive and an empty <c>--jvm-args</c> clears the token set.
/// <c>--java</c> accepts <c>automatic</c>, <c>managed</c>, or an absolute path to a Java
/// installation.</summary>
public sealed record DefaultsSetInput(
    [property: Option("--min-memory", help: "Default minimum JVM heap in MiB (-Xms).")]
    int? MinMemoryMiB = null,
    [property: Option("--max-memory", help: "Default maximum JVM heap in MiB (-Xmx).")]
    int? MaxMemoryMiB = null,
    [property: Option("--width", help: "Default game window width in pixels.")]
    int? Width = null,
    [property: Option("--height", help: "Default game window height in pixels.")]
    int? Height = null,
    [property: Flag("--fullscreen", help: "New instances start fullscreen.")]
    bool Fullscreen = false,
    [property: Flag("--windowed", help: "New instances start windowed.")]
    bool Windowed = false,
    [property: Option("--jvm-args", help:
        "Whitespace-separated JVM argument tokens; replaces the whole set, empty clears it.")]
    string? JvmArgs = null,
    [property: Option("--java", help:
        "'automatic', 'managed', or an absolute path to a Java installation."),
        Completer(typeof(JavaRuntimeCompleter))]
    string? Java = null);

/// <summary>The defaults as a typed payload, so a GUI reads the settled values instead of parsing
/// labels. <see cref="JavaMode"/> is the policy token (<c>automatic</c>, <c>managed</c>,
/// <c>explicit</c>) and <see cref="JavaTarget"/> the executable for an explicit policy.</summary>
internal sealed record MinecraftDefaultsView(
    int MinimumMemoryMiB,
    int MaximumMemoryMiB,
    int Width,
    int Height,
    bool Fullscreen,
    IReadOnlyList<string> ExtraJvmArguments,
    string JavaMode,
    string? JavaTarget)
{
    public static MinecraftDefaultsView Of(MinecraftDefaults defaults) => new(
        defaults.MinimumMemoryMiB,
        defaults.MaximumMemoryMiB,
        defaults.Width,
        defaults.Height,
        defaults.Fullscreen,
        defaults.ExtraJvmArguments,
        defaults.Java.Mode switch
        {
            MinecraftJavaMode.Automatic => "automatic",
            MinecraftJavaMode.Managed => "managed",
            MinecraftJavaMode.Discovered => "discovered",
            _ => "explicit",
        },
        defaults.Java.Target);
}

internal sealed class DefaultsProductPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.product.defaults");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        // Declaring the component here keeps the durable defaults row versioned by the host's
        // component store instead of being an unversioned JSON blob.
        builder.Component<MinecraftDefaults>();
        builder.Export<IDefaultsOperations>(_ => new DefaultsOperationsAdapter(Store()));
        builder.AddCommandsFromAssembly(
            typeof(DefaultsProductPlugin).Assembly, typeof(IDefaultsOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft defaults store is not active.");
}

internal sealed class DefaultsOperationsAdapter(IStore store) : IDefaultsOperations
{
    private readonly MinecraftDefaultsRegistry _defaults = new(store);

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
                ("defaults.show", DefaultsShowInput) =>
                    Present(await _defaults.LoadAsync(ct).ConfigureAwait(false), "Instance defaults"),
                ("defaults.set", DefaultsSetInput set) =>
                    await SetAsync(set, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Defaults operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> SetAsync(
        DefaultsSetInput input,
        CancellationToken ct)
    {
        if (input.Fullscreen && input.Windowed)
            return ProductCommandResult.Failure(
                "Choose either --fullscreen or --windowed, not both.");

        var current = await _defaults.LoadAsync(ct).ConfigureAwait(false);
        var java = input.Java is null ? current.Java : ParseJava(input.Java);
        var defaults = current with
        {
            MinimumMemoryMiB = input.MinMemoryMiB ?? current.MinimumMemoryMiB,
            MaximumMemoryMiB = input.MaxMemoryMiB ?? current.MaximumMemoryMiB,
            Width = input.Width ?? current.Width,
            Height = input.Height ?? current.Height,
            // Neither flag leaves the current mode; the two are mutually exclusive above.
            Fullscreen = input.Fullscreen || (!input.Windowed && current.Fullscreen),
            ExtraJvmArguments = input.JvmArgs is null
                ? current.ExtraJvmArguments
                : input.JvmArgs.Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            Java = java,
        };

        var saved = await _defaults.SaveAsync(defaults, ct).ConfigureAwait(false);
        return Present(saved, "Default instance settings saved");
    }

    private static MinecraftJavaPolicy ParseJava(string value)
    {
        if (string.Equals(value, "automatic", StringComparison.OrdinalIgnoreCase))
            return new MinecraftJavaPolicy();
        if (string.Equals(value, "managed", StringComparison.OrdinalIgnoreCase))
            return new MinecraftJavaPolicy(MinecraftJavaMode.Managed);
        if (!Path.IsPathFullyQualified(value))
            throw new ArgumentException(
                "Java must be 'automatic', 'managed', or an absolute path.");
        return new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, Target: value);
    }

    private static ProductCommandResult Present(MinecraftDefaults defaults, string title)
    {
        var fields = new ResultField[]
        {
            new("Minimum memory", $"{defaults.MinimumMemoryMiB} MiB"),
            new("Maximum memory", $"{defaults.MaximumMemoryMiB} MiB"),
            new("Window", $"{defaults.Width}x{defaults.Height}"),
            new("Fullscreen", defaults.Fullscreen ? "yes" : "no"),
            new("JVM args", defaults.ExtraJvmArguments.Count == 0
                ? "none"
                : string.Join(' ', defaults.ExtraJvmArguments)),
            new("Java", MinecraftLauncherView.JavaSummary(defaults.Java)),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(title, fields),
            MinecraftDefaultsView.Of(defaults));
    }
}
