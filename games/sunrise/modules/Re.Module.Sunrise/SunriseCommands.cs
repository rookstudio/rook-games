using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Sunrise;

/// <summary>Sunrise use cases exposed to the separate <c>rl sunrise</c> surface.</summary>
public interface ISunriseOperations : IProductOperations;

/// <summary>A read-only listing of Sunrise instances for Tab completion. The surface layer reads
/// the local instance state; the completer stays a thin filter.</summary>
public interface ISunriseInstanceListing
{
    /// <summary>Every Sunrise instance as an id and a human description.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes a Sunrise instance id or name without touching the Minecraft instance store.</summary>
public sealed class SunriseInstanceCompleter(ISunriseInstanceListing listing) : ICompletionSource
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request,
        CancellationToken ct)
    {
        var all = await listing.ListAsync(ct).ConfigureAwait(false);
        return
        [
            .. all.Where(candidate => candidate.Value.StartsWith(
                request.Prefix, StringComparison.OrdinalIgnoreCase)),
        ];
    }
}

/// <summary>Shows the local installation, account and selected-instance status.</summary>
[Command("re.product/sunrise.status", Summary = "Show Sunrise installation status",
    PayloadType = "SunriseStatusView",
    Examples = new[] { "rl sunrise status" })]
public sealed class SunriseStatusCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseStatusInput>(service, "sunrise.status");

/// <summary>Input for Sunrise status.</summary>
public sealed record SunriseStatusInput();

/// <summary>Lists the instances this launcher manages.</summary>
[Command("re.product/sunrise.instances", Summary = "List Sunrise instances",
    PayloadType = "SunriseInstanceList",
    Examples = new[] { "rl sunrise instances" })]
public sealed class SunriseInstancesCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseInstancesInput>(service, "sunrise.instances");

/// <summary>Input for the Sunrise instance listing.</summary>
public sealed record SunriseInstancesInput();

/// <summary>Shows one Sunrise instance.</summary>
[Command("re.product/sunrise.show", Summary = "Show a Sunrise instance",
    PayloadType = "SunriseInstanceView",
    Examples = new[] { "rl sunrise show MyInstance" })]
public sealed class SunriseShowCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseShowInput>(service, "sunrise.show");

/// <summary>Input for showing one Sunrise instance.</summary>
public sealed record SunriseShowInput(
    [property: Argument("instance", help: "The Sunrise instance id or name (Tab-completes)."),
        Completer(typeof(SunriseInstanceCompleter))]
    string Instance);

/// <summary>Describes or starts the installed Sunrise game binary directly.</summary>
[Command("re.product/sunrise.play", Summary = "Play a Sunrise instance",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the installed game process by default; pass --allow-launch to start "
        + "sunrise-client directly. A selected online account with a Mojang session supplies the "
        + "session; --offline uses an offline profile without any account.",
    Examples = new[]
    {
        "rl sunrise play",
        "rl sunrise play MyInstance --allow-launch",
        "rl sunrise play --offline --username Steve --allow-launch",
    })]
public sealed class SunrisePlayCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunrisePlayInput>(service, "sunrise.play");

/// <summary>Input for Sunrise Play.</summary>
public sealed record SunrisePlayInput(
    [property: Argument("instance", required: false, help:
        "The Sunrise instance id or name; defaults to the selected Sunrise instance."),
        Completer(typeof(SunriseInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--allow-launch", help:
        "Actually start the installed Sunrise game; without it the command describes the process "
        + "it would start.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--offline", help:
        "Start without a Microsoft session, using an offline profile.")]
    bool Offline = false,
    [property: Option("--username", help:
        "The offline player name; defaults to the selected offline account or Player.")]
    string? Username = null);

/// <summary>Downloads and installs a Sunrise build directly from its published archive.</summary>
[Command("re.product/sunrise.install", Summary = "Install a Sunrise build",
    PayloadType = "SunriseResultView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download the newest published Sunrise game build (or --build TAG), verify its SHA-256 "
        + "and install it without any separate launcher. Nothing is fetched or written until "
        + "--allow-network and --allow-write are both given.",
    Examples = new[]
    {
        "rl sunrise install --allow-network --allow-write",
        "rl sunrise install --build dev-2026-11-24-f8aa80e --allow-network --allow-write",
    })]
public sealed class SunriseInstallCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseInstallInput>(service, "sunrise.install");

/// <summary>Input for installing a Sunrise build.</summary>
public sealed record SunriseInstallInput(
    [property: Option("--build", help:
        "The release tag to install; absent installs the newest published build.")]
    string? Version = null,
    [property: Flag("--allow-network", help:
        "Allow the GitHub release feed, checksum and archive requests.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help:
        "Write the verified build into the launcher's Sunrise root.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Prepares an installed build from Mojang's public files.</summary>
[Command("re.product/sunrise.prepare", Summary = "Prepare Sunrise resources",
    PayloadType = "SunriseResultView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download an installed build's Minecraft metadata, jars, libraries and assets from Mojang, "
        + "then run the archive's sunrise-prepare tool. No separate launcher and no owner account "
        + "are needed. Nothing is fetched or written until --allow-network and --allow-write are "
        + "both given.",
    Examples = new[]
    {
        "rl sunrise prepare --allow-network --allow-write",
        "rl sunrise prepare --java-home /path/to/jdk-25 --allow-network --allow-write",
    })]
public sealed class SunrisePrepareCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunrisePrepareInput>(service, "sunrise.prepare");

/// <summary>Input for preparing a Sunrise build.</summary>
public sealed record SunrisePrepareInput(
    [property: Option("--build", help:
        "The installed build to prepare; absent uses the selected one.")]
    string? Version = null,
    [property: Option("--java-home", help:
        "A Java 25+ home for the exporter; absent finds one or downloads a JDK.")]
    string? JavaHome = null,
    [property: Flag("--allow-network", help:
        "Allow Mojang's metadata, jars, libraries and asset requests (and a JDK download when "
        + "no Java is found).", Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help:
        "Write the build's cache and prepared resources.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Installs a build and prepares its resources in one step.</summary>
[Command("re.product/sunrise.setup", Summary = "Install and prepare Sunrise",
    PayloadType = "SunriseResultView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Download and verify the newest published Sunrise build (or --build TAG), then prepare "
        + "its resources from Mojang's public files. This is the shortest first-run path. Nothing "
        + "is fetched or written until --allow-network and --allow-write are both given.",
    Examples = new[]
    {
        "rl sunrise setup --allow-network --allow-write",
        "rl sunrise setup --java-home /path/to/jdk-25 --allow-network --allow-write",
    })]
public sealed class SunriseSetupCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseSetupInput>(service, "sunrise.setup");

/// <summary>Input for the one-step install-and-prepare flow.</summary>
public sealed record SunriseSetupInput(
    [property: Option("--build", help:
        "The release tag to install; absent installs the newest published build.")]
    string? Version = null,
    [property: Option("--java-home", help:
        "A Java 25+ home for the exporter; absent finds one or downloads a JDK.")]
    string? JavaHome = null,
    [property: Flag("--allow-network", help:
        "Allow the GitHub release feed and Mojang's public file requests.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false,
    [property: Flag("--allow-write", help:
        "Write the build and its prepared resources.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Creates a named Sunrise game folder and selects it.</summary>
[Command("re.product/sunrise.create", Summary = "Create a Sunrise instance",
    Examples = new[] { "rl sunrise create Survival" })]
public sealed class SunriseCreateCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseCreateInput>(service, "sunrise.create");

/// <summary>Input for creating a Sunrise instance.</summary>
public sealed record SunriseCreateInput(
    [property: Argument("name", help: "The new instance's display name.")]
    string Name);

/// <summary>Copies a port/pack game folder into a launcher-owned Sunrise instance.</summary>
[Command("re.product/sunrise.import", Summary = "Import a ported/pack Sunrise folder",
    PayloadType = "SunriseImportView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Copy a port or pack game folder into the launcher's own instance root. The source launcher "
        + "data is never linked or modified; a conflict leaves no instance record.",
    Examples = new[] { "rl sunrise import Packed --from /path/to/game --kind pack" })]
public sealed class SunriseImportCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseImportInput>(service, "sunrise.import");

/// <summary>Input for importing a port/pack folder.</summary>
public sealed record SunriseImportInput(
    [property: Argument("name")] string Name,
    [property: Option("--from", help: "Source game folder.", Effect = ParamEffect.Write, Control = ParamControl.Directory)]
    string From,
    [property: Option("--kind", help: "port or pack; defaults to pack.")]
    string? Kind = null);

/// <summary>Shows the installed Sunrise server entrypoint without starting it.</summary>
[Command("re.product/sunrise.server.command", Summary = "Show the Sunrise server command",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl sunrise server command" })]
public sealed class SunriseServerCommandCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseServerCommandInput>(
        service, "sunrise.server.command");

/// <summary>Input for the Sunrise server preview.</summary>
public sealed record SunriseServerCommandInput();

/// <summary>Selects the instance Play uses by default.</summary>
[Command("re.product/sunrise.select", Summary = "Select a Sunrise instance",
    Examples = new[] { "rl sunrise select Survival" })]
public sealed class SunriseSelectCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseSelectInput>(service, "sunrise.select");

/// <summary>Input for selecting a Sunrise instance.</summary>
public sealed record SunriseSelectInput(
    [property: Argument("instance", help: "The instance id or name (Tab-completes)."),
        Completer(typeof(SunriseInstanceCompleter))]
    string Instance);

/// <summary>Removes an instance record; its game folder stays.</summary>
[Command("re.product/sunrise.remove", Summary = "Remove a Sunrise instance",
    Examples = new[] { "rl sunrise remove Survival" })]
public sealed class SunriseRemoveCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseRemoveInput>(service, "sunrise.remove");

/// <summary>Input for removing a Sunrise instance.</summary>
public sealed record SunriseRemoveInput(
    [property: Argument("instance", help: "The instance id or name (Tab-completes)."),
        Completer(typeof(SunriseInstanceCompleter))]
    string Instance);

/// <summary>Lists installed Sunrise builds, or every published build with <c>--available</c>.</summary>
[Command("re.product/sunrise.versions", Summary = "List Sunrise versions",
    PayloadType = "SunriseVersionList",
    Examples = new[]
    {
        "rl sunrise versions",
        "rl sunrise versions --available --allow-network",
    })]
public sealed class SunriseVersionsCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseVersionsInput>(service, "sunrise.versions");

/// <summary>Input for Sunrise version listing.</summary>
public sealed record SunriseVersionsInput(
    [property: Flag("--available", help:
        "Also list every published build from Sunrise's release source; needs --allow-network.")]
    bool Available = false,
    [property: Flag("--allow-network", help:
        "Allow the GitHub release feed request that --available needs.",
        Effect = ParamEffect.Network)]
    bool AllowNetwork = false);

/// <summary>Lists the selected online account and whether a Mojang session is available.</summary>
[Command("re.product/sunrise.accounts", Summary = "Show the Sunrise Play session",
    PayloadType = "SunriseAccountView",
    Examples = new[] { "rl sunrise accounts" })]
public sealed class SunriseAccountsCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseAccountsInput>(service, "sunrise.accounts");

/// <summary>Input for Sunrise account listing.</summary>
public sealed record SunriseAccountsInput();

/// <summary>Lists local pack archives installed in one instance.</summary>
[Command("re.product/sunrise.packs", Summary = "List Sunrise pack archives",
    PayloadType = "SunrisePackList",
    Examples = new[] { "rl sunrise packs", "rl sunrise packs MyInstance" })]
public sealed class SunrisePacksCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunrisePacksInput>(service, "sunrise.packs");

/// <summary>Input for the local pack listing.</summary>
public sealed record SunrisePacksInput(
    [property: Argument("instance", required: false, help:
        "The Sunrise instance id or name; defaults to the selected instance."),
        Completer(typeof(SunriseInstanceCompleter))]
    string? Instance = null);

/// <summary>A pack archive found in a local instance.</summary>
public sealed record SunrisePackView(string Name, string Path, long Bytes);

/// <summary>Lists local content installed in one instance.</summary>
[Command("re.product/sunrise.mods", Summary = "List Sunrise instance mods",
    PayloadType = "SunriseModList",
    Examples = new[] { "rl sunrise mods", "rl sunrise mods MyInstance" })]
public sealed class SunriseModsCommand(ISunriseOperations service)
    : ProductCommand<ISunriseOperations, SunriseModsInput>(service, "sunrise.mods");

/// <summary>Input for the Sunrise mod listing.</summary>
public sealed record SunriseModsInput(
    [property: Argument("instance", required: false, help:
        "The Sunrise instance id or name; defaults to the selected instance."),
        Completer(typeof(SunriseInstanceCompleter))]
    string? Instance = null);

/// <summary>Adds the separate Sunrise product commands to a plugin.</summary>
public static class SunriseCommandRegistration
{
    /// <summary>Registers the local installation, instance and consented Play paths.</summary>
    public static void AddSunriseCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<SunriseStatusCommand, SunriseStatusInput, ProductCommandResult>();
        builder.AddCommand<SunriseInstancesCommand, SunriseInstancesInput, ProductCommandResult>();
        builder.AddCommand<SunriseShowCommand, SunriseShowInput, ProductCommandResult>();
        builder.AddCommand<SunrisePlayCommand, SunrisePlayInput, ProductCommandResult>();
        builder.AddCommand<SunriseInstallCommand, SunriseInstallInput, ProductCommandResult>();
        builder.AddCommand<SunrisePrepareCommand, SunrisePrepareInput, ProductCommandResult>();
        builder.AddCommand<SunriseSetupCommand, SunriseSetupInput, ProductCommandResult>();
        builder.AddCommand<SunriseCreateCommand, SunriseCreateInput, ProductCommandResult>();
        builder.AddCommand<SunriseImportCommand, SunriseImportInput, ProductCommandResult>();
        builder.AddCommand<SunriseServerCommandCommand, SunriseServerCommandInput, ProductCommandResult>();
        builder.AddCommand<SunriseSelectCommand, SunriseSelectInput, ProductCommandResult>();
        builder.AddCommand<SunriseRemoveCommand, SunriseRemoveInput, ProductCommandResult>();
        builder.AddCommand<SunriseVersionsCommand, SunriseVersionsInput, ProductCommandResult>();
        builder.AddCommand<SunriseAccountsCommand, SunriseAccountsInput, ProductCommandResult>();
        builder.AddCommand<SunriseModsCommand, SunriseModsInput, ProductCommandResult>();
        builder.AddCommand<SunrisePacksCommand, SunrisePacksInput, ProductCommandResult>();
    }
}
