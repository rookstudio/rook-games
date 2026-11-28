using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Lists the Java runtime each instance resolves to.</summary>
[Command("re.product/minecraft.java.list", Summary = "List the Java each instance uses",
    PayloadType = "LauncherJavaRuntimeListView",
    Description =
        "Show, one row per instance, the Java runtime that instance will launch on \u2014 its "
        + "policy (automatic, managed, or an explicit path) and the resolved executable. Needs no "
        + "instance selected; run java doctor --instance for one instance in detail.",
    Examples = new[] { "rl minecraft java list" })]
public sealed class JavaListCommand(IJavaOperations service)
    : ProductCommand<IJavaOperations, JavaListInput>(service, "java.list");

/// <summary>Input for Java runtime listing.</summary>
public sealed record JavaListInput();

/// <summary>Selects the Java policy or runtime for an instance.</summary>
[Command("re.product/minecraft.java.select", Summary = "Select Java for an instance",
    Examples = new[] { "rl minecraft java select MyPack automatic", "rl minecraft java select MyPack managed" })]
public sealed class JavaSelectCommand(IJavaOperations service)
    : ProductCommand<IJavaOperations, JavaSelectInput>(service, "java.select");

/// <summary>Input for Java selection.</summary>
public sealed record JavaSelectInput(
    [property: Argument("instance", help: "The instance to set Java for (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("runtime", help:
        "Java to use: 'automatic' to let the launcher pick, 'managed' for a launcher-managed runtime, "
        + "or an absolute path to a Java installation (Tab-completes)."),
        Completer(typeof(JavaRuntimeCompleter))]
    string Runtime);

/// <summary>Installs a managed Java runtime.</summary>
[Command("re.product/minecraft.java.install", Summary = "Install a managed Java runtime",
    Execution = CommandExecution.LongRunning,
    Examples = new[] { "rl minecraft java install 17" })]
public sealed class JavaInstallCommand(IJavaOperations service)
    : ProductCommand<IJavaOperations, JavaInstallInput>(service, "java.install");

/// <summary>Input for managed Java installation.</summary>
public sealed record JavaInstallInput(
    [property: Argument("major", help: "Java major version to install, e.g. 8, 17 or 21.")] int Major,
    [property: Option("--allow-sources", help:
        "Allow the network downloads a managed runtime needs, by host prefix or 'all'. The install "
        + "is refused without consent.", Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--background", help:
        "Run the runtime fetch in the daemon so it survives this command exiting; requires a running "
        + "daemon (rl daemon start). Without --json the command attaches a live view.")]
    bool Background = false);

/// <summary>Checks Java compatibility and executable state.</summary>
[Command("re.product/minecraft.java.doctor", Summary = "Check Java runtime health",
    Examples = new[] { "rl minecraft java doctor --instance MyPack" })]
public sealed class JavaDoctorCommand(IJavaOperations service)
    : ProductCommand<IJavaOperations, JavaDoctorInput>(service, "java.doctor");

/// <summary>Input for Java diagnostics.</summary>
public sealed record JavaDoctorInput(
    [property: Option("--instance", help:
        "Check the Java resolved for this instance (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Adds all Java commands to a plugin.</summary>
public static class JavaCommandRegistration
{
    /// <summary>Registers the full Java command declaration surface.</summary>
    public static void AddJavaCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<JavaListCommand, JavaListInput, ProductCommandResult>();
        builder.AddCommand<JavaInstallCommand, JavaInstallInput, ProductCommandResult>();
        builder.AddAvailableJavaCommands();
    }

    /// <summary>Registers Java commands backed by available operations.</summary>
    public static void AddAvailableJavaCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<JavaSelectCommand, JavaSelectInput, ProductCommandResult>();
        builder.AddCommand<JavaDoctorCommand, JavaDoctorInput, ProductCommandResult>();
    }
}
