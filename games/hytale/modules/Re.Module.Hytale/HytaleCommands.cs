using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Hytale;

/// <summary>Hytale use cases exposed to the separate <c>rl hytale</c> surface.</summary>
public interface IHytaleOperations : IProductOperations;

/// <summary>Instance names for Tab completion, read from the module's durable state.</summary>
public interface IHytaleInstanceListing
{
    /// <summary>Every instance as an id and a human description.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Offline profile names for Tab completion.</summary>
public interface IHytaleProfileListing
{
    /// <summary>Every profile as an id and a human description.</summary>
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes an instance id or display name.</summary>
public sealed class HytaleInstanceCompleter(IHytaleInstanceListing listing) : ICompletionSource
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

/// <summary>Completes an offline profile id or display name.</summary>
public sealed class HytaleProfileCompleter(IHytaleProfileListing listing) : ICompletionSource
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

/// <summary>Shows the local install, instance, profile and runtime readiness.</summary>
[Command("re.product/hytale.status", Summary = "Show Hytale installation status",
    PayloadType = "HytaleStatusView",
    Examples = new[] { "rl hytale status" })]
public sealed class HytaleStatusCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleStatusInput>(service, "hytale.status");

/// <summary>Input for the status read.</summary>
public sealed record HytaleStatusInput();

/// <summary>Registers the preferred install and creates a named offline profile.</summary>
[Command("re.product/hytale.setup", Summary = "Set up Hytale for offline play",
    PayloadType = "HytaleSetupView",
    Description =
        "Finds an installed Hytale client, registers one launcher instance over it and creates a "
        + "named offline profile. Use 'rl hytale install' first when no client exists.",
    Examples = new[]
    {
        "rl hytale setup --name Player",
        "rl hytale setup --name Player --game-dir /path/to/game",
    })]
public sealed class HytaleSetupCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleSetupInput>(service, "hytale.setup");

/// <summary>Input for first-run setup.</summary>
public sealed record HytaleSetupInput(
    [property: Option("--name", required: true, help:
        "The offline profile name: 3-16 letters, digits, '_' or '-'.")]
    string Name,
    [property: Option("--source", help:
        "A discovered install id from 'rl hytale instance discover'.")]
    string? Source = null,
    [property: Option("--game-dir", help:
        "An explicit Hytale game directory containing Client/.",
        Control = ParamControl.Directory)]
    string? GameDirectory = null,
    [property: Option("--user-data", help:
        "An explicit UserData directory; absent uses the install's or a launcher-owned one.",
        Control = ParamControl.Directory)]
    string? UserData = null,
    [property: Flag("--isolated", help:
        "Create launcher-owned user data instead of borrowing the install's UserData.",
        Effect = ParamEffect.Write)]
    bool Isolated = false,
    [property: Option("--java", help:
        "A Java 25 executable; absent finds the bundled JRE or PATH.",
        Control = ParamControl.File)]
    string? Java = null,
    [property: Flag("--force", help:
        "Replace an existing default instance record that points at another tree.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Installs the stock client package into the official layout without the launcher.</summary>
[Command("re.product/hytale.install", Summary = "Install the Hytale client",
    PayloadType = "HytaleInstallResultView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Uses the official Hytale downloader device-code flow to download and verify the stock "
        + "client, then extracts it under Hytale/install/<patchline>/package/game/latest. It does "
        + "not require the official launcher. A Hytale account with game access or a user-added "
        + "mirror is still required; no public mirror is bundled. Use --mirror for a stored "
        + "descriptor or --archive for a package you already have.",
    Examples = new[]
    {
        "rl hytale install --allow-download",
        "rl hytale install --archive ~/Downloads/hytale.zip",
        "rl hytale install --patchline pre-release --allow-download",
    })]
public sealed class HytaleInstallCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstallInput>(service, "hytale.install");

/// <summary>Input for the standalone client install.</summary>
public sealed record HytaleInstallInput(
    [property: Option("--patchline", help:
        "The Hytale patchline to install: release (default) or pre-release.")]
    string Patchline = "release",
    [property: Option("--archive", help:
        "Import an official Hytale package ZIP instead of downloading.",
        Control = ParamControl.File)]
    string? Archive = null,
    [property: Option("--mirror", help:
        "Install a full build from a mirror added with 'rl hytale mirror add'.")]
    string? Mirror = null,
    [property: Option("--build", help:
        "A specific mirror build number; absent selects the newest full build.")]
    string? Version = null,
    [property: Flag("--allow-download", help:
        "Allow the official Hytale download or a mirror transfer.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--force", help:
        "Replace an existing install at the same patchline.",
        Effect = ParamEffect.Write)]
    bool Force = false);

/// <summary>Adds one user-managed mirror descriptor.</summary>
[Command("re.product/hytale.mirror.add", Summary = "Add a Hytale mirror",
    PayloadType = "HytaleMirrorView",
    Description =
        "Stores a HyPrism-compatible .mirror.json from a local file or HTTPS URL. The descriptor "
        + "must be a pattern source with a FullBuildUrl; the user chooses which mirror to trust. "
        + "A remote descriptor needs --allow-download.",
    Examples = new[]
    {
        "rl hytale mirror add community ~/Downloads/community.mirror.json",
        "rl hytale mirror add community https://mirror.example/hytale.json --allow-download",
    })]
public sealed class HytaleMirrorAddCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleMirrorAddInput>(
        service, "hytale.mirror.add");

/// <summary>Input for adding one mirror.</summary>
public sealed record HytaleMirrorAddInput(
    [property: Argument("name", help: "A display name for this mirror.")]
    string Name,
    [property: Argument("source", help: "A local .mirror.json path, an HTTPS URL, or inline JSON.")]
    string Source,
    [property: Flag("--allow-download", help:
        "Allow loading a descriptor from an HTTPS URL.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false);

/// <summary>Lists user-managed mirrors.</summary>
[Command("re.product/hytale.mirror.list", Summary = "List Hytale mirrors",
    PayloadType = "HytaleMirrorList",
    Examples = new[] { "rl hytale mirror list" })]
public sealed class HytaleMirrorListCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleMirrorListInput>(
        service, "hytale.mirror.list");

/// <summary>Input for the mirror listing.</summary>
public sealed record HytaleMirrorListInput();

/// <summary>Removes one user-managed mirror.</summary>
[Command("re.product/hytale.mirror.remove", Summary = "Remove a Hytale mirror",
    PayloadType = "HytaleMirrorRemoveView",
    Examples = new[] { "rl hytale mirror remove community --yes" })]
public sealed class HytaleMirrorRemoveCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleMirrorRemoveInput>(
        service, "hytale.mirror.remove");

/// <summary>Input for removing one mirror.</summary>
public sealed record HytaleMirrorRemoveInput(
    [property: Argument("mirror", help: "The mirror id or display name.")]
    string Mirror,
    [property: Flag("--yes", help: "Confirm removing the mirror definition.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Previews or starts the stock client in offline mode.</summary>
[Command("re.product/hytale.play", Summary = "Play Hytale",
    PayloadType = "HytalePlayView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Describes the exact HytaleClient process by default; --allow-launch starts it under the "
        + "platform supervisor and waits for exit. Offline play uses a local name and UUID; "
        + "--online or --account starts the stock client with official game-session tokens.",
    Examples = new[]
    {
        "rl hytale play",
        "rl hytale play --allow-launch",
        "rl hytale play --online --allow-launch",
        "rl hytale play --account Player --args \"-windowed\" --allow-launch",
    })]
public sealed class HytalePlayCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytalePlayInput>(service, "hytale.play");

/// <summary>Input for Play.</summary>
public sealed record HytalePlayInput(
    [property: Argument("instance", required: false, help:
        "The Hytale instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Option("--profile", help:
        "The offline profile id or name; defaults to the selected profile."),
        Completer(typeof(HytaleProfileCompleter))]
    string? Profile = null,
    [property: Flag("--online", help:
        "Launch with the selected official Hytale account instead of an offline profile.",
        Effect = ParamEffect.Network | ParamEffect.Process)]
    bool Online = false,
    [property: Option("--account", help:
        "Official Hytale account id or name; implies --online.")]
    string? Account = null,
    [property: Option("--args", help:
        "Extra HytaleClient arguments, space-separated. Quote the whole value.")]
    string? Args = null,
    [property: Option("--java", help:
        "Use this Java 25 executable for this launch only.",
        Control = ParamControl.File)]
    string? Java = null,
    [property: Flag("--allow-launch", help:
        "Actually start Hytale; without it the command only describes the process.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Lists discovered Hytale trees and every root searched.</summary>
[Command("re.product/hytale.instance.discover", Summary = "Discover Hytale installs",
    PayloadType = "HytaleDiscoveryView", Execution = CommandExecution.ReadOnly,
    Description =
        "Reads the official launcher, Flatpak, HyPrism and hrs-launcher layouts plus "
        + "RL_HYTALE_ROOT/RL_HYTALE_GAME_DIR. It never writes, downloads or starts anything.",
    Examples = new[] { "rl hytale instance discover" })]
public sealed class HytaleInstanceDiscoverCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceDiscoverInput>(
        service, "hytale.instance.discover");

/// <summary>Input for discovery.</summary>
public sealed record HytaleInstanceDiscoverInput();

/// <summary>Lists registered instances.</summary>
[Command("re.product/hytale.instance.list", Summary = "List Hytale instances",
    PayloadType = "HytaleInstanceList",
    Examples = new[] { "rl hytale instance list" })]
public sealed class HytaleInstanceListCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceListInput>(
        service, "hytale.instance.list");

/// <summary>Input for the instance listing.</summary>
public sealed record HytaleInstanceListInput();

/// <summary>Registers one named instance over a discovered or explicit game tree.</summary>
[Command("re.product/hytale.instance.add", Summary = "Add a Hytale instance",
    PayloadType = "HytaleInstanceView",
    Description =
        "Registers a named launcher record over an existing Hytale game tree. It does not copy "
        + "the game; user data is borrowed from the tree or created under the launcher's root.",
    Examples = new[]
    {
        "rl hytale instance add Play --source official",
        "rl hytale instance add Play --game-dir /path/to/game --isolated",
    })]
public sealed class HytaleInstanceAddCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceAddInput>(
        service, "hytale.instance.add");

/// <summary>Input for adding an instance.</summary>
public sealed record HytaleInstanceAddInput(
    [property: Argument("name", help: "A display name for this instance.")]
    string Name,
    [property: Option("--source", help:
        "A discovered install id from 'rl hytale instance discover'.")]
    string? Source = null,
    [property: Option("--game-dir", help:
        "An explicit Hytale game directory containing Client/.",
        Control = ParamControl.Directory)]
    string? GameDirectory = null,
    [property: Option("--user-data", help:
        "An explicit UserData directory; absent uses the tree's or a launcher-owned one.",
        Control = ParamControl.Directory)]
    string? UserData = null,
    [property: Flag("--isolated", help:
        "Create launcher-owned user data instead of borrowing the tree's UserData.",
        Effect = ParamEffect.Write)]
    bool Isolated = false,
    [property: Option("--java", help:
        "A Java 25 executable for this instance.",
        Control = ParamControl.File)]
    string? Java = null);

/// <summary>Shows one instance's local facts.</summary>
[Command("re.product/hytale.instance.show", Summary = "Show a Hytale instance",
    PayloadType = "HytaleInstanceView",
    Examples = new[] { "rl hytale instance show Play" })]
public sealed class HytaleInstanceShowCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceShowInput>(
        service, "hytale.instance.show");

/// <summary>Input for showing one instance.</summary>
public sealed record HytaleInstanceShowInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance);

/// <summary>Selects the instance Play uses.</summary>
[Command("re.product/hytale.instance.use", Summary = "Select a Hytale instance",
    PayloadType = "HytaleInstanceView",
    Examples = new[] { "rl hytale instance use Play" })]
public sealed class HytaleInstanceUseCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceUseInput>(
        service, "hytale.instance.use");

/// <summary>Input for selecting an instance.</summary>
public sealed record HytaleInstanceUseInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance);

/// <summary>Removes one launcher instance record.</summary>
[Command("re.product/hytale.instance.remove", Summary = "Remove a Hytale instance",
    PayloadType = "HytaleInstanceRemoveView",
    Description =
        "Removes the launcher record only. --delete-user-data additionally deletes user data the "
        + "launcher created; borrowed data from an official or other launcher tree is never deleted.",
    Examples = new[]
    {
        "rl hytale instance remove Play --yes",
        "rl hytale instance remove Play --yes --delete-user-data",
    })]
public sealed class HytaleInstanceRemoveCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceRemoveInput>(
        service, "hytale.instance.remove");

/// <summary>Input for removing an instance.</summary>
public sealed record HytaleInstanceRemoveInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Flag("--yes", help: "Confirm removing the launcher record.",
        Effect = ParamEffect.Delete)]
    bool Yes = false,
    [property: Flag("--delete-user-data", help:
        "Also delete launcher-owned user data; borrowed data is refused.",
        Effect = ParamEffect.Delete, Requires = ["--yes"])]
    bool DeleteUserData = false);

/// <summary>The removal result.</summary>
public sealed record HytaleInstanceRemoveView(string InstanceId, bool DeletedUserData);

/// <summary>Inspects or selects the Java 25 executable for one instance.</summary>
[Command("re.product/hytale.instance.java", Summary = "Inspect or select Hytale Java",
    PayloadType = "HytaleJavaView",
    Description =
        "Runs 'java -version' and reports whether the runtime is Java 25 or newer. Pass --java "
        + "to record an executable, or omit it to return to discovery.",
    Examples = new[]
    {
        "rl hytale instance java Play",
        "rl hytale instance java Play --java /path/to/java25",
    })]
public sealed class HytaleInstanceJavaCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleInstanceJavaInput>(
        service, "hytale.instance.java");

/// <summary>Input for the Java inspection.</summary>
public sealed record HytaleInstanceJavaInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Option("--java", help:
        "A Java 25 executable to record; omit to inspect the current one.",
        Control = ParamControl.File)]
    string? Java = null,
    [property: Flag("--auto", help:
        "Clear the instance override and return to bundled/PATH discovery.",
        Effect = ParamEffect.Write)]
    bool Auto = false);

/// <summary>Lists offline profiles.</summary>
[Command("re.product/hytale.profile.list", Summary = "List Hytale offline profiles",
    PayloadType = "HytaleProfileList",
    Examples = new[] { "rl hytale profile list" })]
public sealed class HytaleProfileListCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleProfileListInput>(
        service, "hytale.profile.list");

/// <summary>Input for the profile listing.</summary>
public sealed record HytaleProfileListInput();

/// <summary>Creates an offline profile with a stable UUID.</summary>
[Command("re.product/hytale.profile.create", Summary = "Create a Hytale offline profile",
    PayloadType = "HytaleProfileView",
    Examples = new[]
    {
        "rl hytale profile create Player",
        "rl hytale profile create Player --uuid 11111111-1111-4111-8111-111111111111",
    })]
public sealed class HytaleProfileCreateCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleProfileCreateInput>(
        service, "hytale.profile.create");

/// <summary>Input for creating a profile.</summary>
public sealed record HytaleProfileCreateInput(
    [property: Argument("name", help: "3-16 letters, digits, '_' or '-'.")]
    string Name,
    [property: Option("--uuid", help: "A fixed RFC 4122 UUID; absent generates one.")]
    string? Uuid = null);

/// <summary>Selects the profile Play uses.</summary>
[Command("re.product/hytale.profile.use", Summary = "Select a Hytale offline profile",
    PayloadType = "HytaleProfileView",
    Examples = new[] { "rl hytale profile use Player" })]
public sealed class HytaleProfileUseCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleProfileUseInput>(
        service, "hytale.profile.use");

/// <summary>Input for selecting a profile.</summary>
public sealed record HytaleProfileUseInput(
    [property: Argument("profile", help: "The profile id or name."),
        Completer(typeof(HytaleProfileCompleter))]
    string Profile);

/// <summary>Deletes one offline profile record.</summary>
[Command("re.product/hytale.profile.delete", Summary = "Delete a Hytale offline profile",
    PayloadType = "HytaleProfileDeleteView",
    Examples = new[] { "rl hytale profile delete Player --yes" })]
public sealed class HytaleProfileDeleteCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleProfileDeleteInput>(
        service, "hytale.profile.delete");

/// <summary>Input for deleting a profile.</summary>
public sealed record HytaleProfileDeleteInput(
    [property: Argument("profile", help: "The profile id or name."),
        Completer(typeof(HytaleProfileCompleter))]
    string Profile,
    [property: Flag("--yes", help: "Confirm deleting the profile record.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>The profile deletion result.</summary>
public sealed record HytaleProfileDeleteView(string ProfileId);

/// <summary>Lists the local mods a selected instance loads.</summary>
[Command("re.product/hytale.mods.list", Summary = "List Hytale mods",
    PayloadType = "HytaleModList",
    Examples = new[] { "rl hytale mods list", "rl hytale mods list Play" })]
public sealed class HytaleModsListCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleModsListInput>(service, "hytale.mods.list");

/// <summary>Input for listing mods.</summary>
public sealed record HytaleModsListInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Copies one local mod archive into an instance.</summary>
[Command("re.product/hytale.mods.add", Summary = "Add a Hytale mod file",
    PayloadType = "HytaleModList",
    Description =
        "Copies one local .jar or .zip into UserData/Mods. Hytale enables mods per world in-game; "
        + "this command never edits world settings.",
    Examples = new[] { "rl hytale mods add Play ./Mod.jar --allow-write" })]
public sealed class HytaleModsAddCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleModsAddInput>(service, "hytale.mods.add");

/// <summary>Input for adding a mod file.</summary>
public sealed record HytaleModsAddInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Argument("path", position: 1, help: "A local .jar or .zip mod archive.",
        Control = ParamControl.File)]
    string Path,
    [property: Flag("--allow-write", help: "Allow copying into UserData/Mods.",
        Effect = ParamEffect.Write)]
    bool AllowWrite = false);

/// <summary>Removes one mod file.</summary>
[Command("re.product/hytale.mods.remove", Summary = "Remove a Hytale mod file",
    PayloadType = "HytaleModList",
    Examples = new[] { "rl hytale mods remove Play ExampleMod.jar --yes" })]
public sealed class HytaleModsRemoveCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleModsRemoveInput>(
        service, "hytale.mods.remove");

/// <summary>Input for removing a mod file.</summary>
public sealed record HytaleModsRemoveInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Argument("file", position: 1, help: "The file name inside UserData/Mods.")]
    string File,
    [property: Flag("--yes", help: "Confirm deleting the mod file.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Lists the local worlds an instance owns.</summary>
[Command("re.product/hytale.worlds.list", Summary = "List Hytale worlds",
    PayloadType = "HytaleWorldList",
    Examples = new[] { "rl hytale worlds list", "rl hytale worlds list Play" })]
public sealed class HytaleWorldsListCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleWorldsListInput>(
        service, "hytale.worlds.list");

/// <summary>Input for listing worlds.</summary>
public sealed record HytaleWorldsListInput(
    [property: Argument("instance", required: false, help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Imports HyPrism instances and non-official profiles into the launcher.</summary>
[Command("re.product/hytale.import-hyprism", Summary = "Import HyPrism state",
    PayloadType = "HytaleImportView",
    Description =
        "Registers every installed HyPrism instance and imports its offline (non-official) "
        + "profiles. HyPrism's own files are read only; nothing is copied or modified.",
    Examples = new[] { "rl hytale import-hyprism" })]
public sealed class HytaleImportHyprismCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleImportHyprismInput>(
        service, "hytale.import-hyprism");

/// <summary>Input for the HyPrism import.</summary>
public sealed record HytaleImportHyprismInput();

/// <summary>Shows local Hytale diagnostics without starting or changing anything.</summary>
[Command("re.product/hytale.doctor", Summary = "Diagnose Hytale readiness",
    PayloadType = "HytaleDoctorView", Execution = CommandExecution.ReadOnly,
    Description =
        "Reads discovery, the selected instance and profile, the Hytale client, assets, Java 25 "
        + "and the process table. It never starts the game or writes state.",
    Examples = new[] { "rl hytale doctor" })]
public sealed class HytaleDoctorCommand(IHytaleOperations service)
    : ProductCommand<IHytaleOperations, HytaleDoctorInput>(service, "hytale.doctor");

/// <summary>Input for the doctor report.</summary>
public sealed record HytaleDoctorInput();

/// <summary>Adds every Hytale command to a plugin.</summary>
public static class HytaleCommandRegistration
{
    /// <summary>Registers the complete command surface.</summary>
    public static void AddHytaleCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<HytaleStatusCommand, HytaleStatusInput, ProductCommandResult>();
        builder.AddCommand<HytaleSetupCommand, HytaleSetupInput, ProductCommandResult>();
        builder.AddCommand<HytaleInstallCommand, HytaleInstallInput, ProductCommandResult>();
        builder.AddCommand<HytaleMirrorAddCommand, HytaleMirrorAddInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleMirrorListCommand, HytaleMirrorListInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleMirrorRemoveCommand, HytaleMirrorRemoveInput,
            ProductCommandResult>();
        builder.AddCommand<HytalePlayCommand, HytalePlayInput, ProductCommandResult>();
        builder.AddCommand<HytaleInstanceDiscoverCommand, HytaleInstanceDiscoverInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceListCommand, HytaleInstanceListInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceAddCommand, HytaleInstanceAddInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceShowCommand, HytaleInstanceShowInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceUseCommand, HytaleInstanceUseInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceRemoveCommand, HytaleInstanceRemoveInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleInstanceJavaCommand, HytaleInstanceJavaInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleProfileListCommand, HytaleProfileListInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleProfileCreateCommand, HytaleProfileCreateInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleProfileUseCommand, HytaleProfileUseInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleProfileDeleteCommand, HytaleProfileDeleteInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleModsListCommand, HytaleModsListInput, ProductCommandResult>();
        builder.AddCommand<HytaleModsAddCommand, HytaleModsAddInput, ProductCommandResult>();
        builder.AddCommand<HytaleModsRemoveCommand, HytaleModsRemoveInput, ProductCommandResult>();
        builder.AddCommand<HytaleWorldsListCommand, HytaleWorldsListInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleImportHyprismCommand, HytaleImportHyprismInput,
            ProductCommandResult>();
        builder.AddCommand<HytaleDoctorCommand, HytaleDoctorInput, ProductCommandResult>();
    }
}
