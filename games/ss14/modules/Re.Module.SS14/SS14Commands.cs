using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.SS14;

/// <summary>SS14 use cases exposed to the separate <c>rl ss14</c> surface.</summary>
public interface ISS14Operations : IProductOperations;

/// <summary>Server addresses for Tab completion, read from favorites and history.</summary>
public interface ISS14ServerListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Account names for Tab completion.</summary>
public interface ISS14AccountListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Installed engine versions for Tab completion.</summary>
public interface ISS14EngineListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Configured hub ids for Tab completion.</summary>
public interface ISS14HubListing
{
    Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct);
}

/// <summary>Completes a server address from favorites and history.</summary>
public sealed class SS14ServerCompleter(ISS14ServerListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var values = await listing.ListAsync(ct).ConfigureAwait(false);
        return [.. values.Where(value => value.Value.StartsWith(
            request.Prefix, StringComparison.OrdinalIgnoreCase))];
    }
}

/// <summary>Completes an SS14 account.</summary>
public sealed class SS14AccountCompleter(ISS14AccountListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var values = await listing.ListAsync(ct).ConfigureAwait(false);
        return [.. values.Where(value => value.Value.StartsWith(
            request.Prefix, StringComparison.OrdinalIgnoreCase))];
    }
}

/// <summary>Completes an installed engine version.</summary>
public sealed class SS14EngineCompleter(ISS14EngineListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var values = await listing.ListAsync(ct).ConfigureAwait(false);
        return [.. values.Where(value => value.Value.StartsWith(
            request.Prefix, StringComparison.OrdinalIgnoreCase))];
    }
}

/// <summary>Completes a configured hub id.</summary>
public sealed class SS14HubCompleter(ISS14HubListing listing) : ICompletionSource
{
    public async Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        var values = await listing.ListAsync(ct).ConfigureAwait(false);
        return [.. values.Where(value => value.Value.StartsWith(
            request.Prefix, StringComparison.OrdinalIgnoreCase))];
    }
}

/// <summary>Shows the local engine, content, account and server readiness.</summary>
[Command("re.product/ss14.status", Summary = "Show Space Station 14 status",
    PayloadType = "SS14StatusView",
    Description = "Reads local engines, cached content, favorites and the selected account only; "
        + "it never contacts a hub or a game server.",
    Examples = new[] { "rl ss14 status" })]
public sealed class SS14StatusCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14StatusInput>(service, "ss14.status");

/// <summary>Input for status.</summary>
public sealed record SS14StatusInput();

/// <summary>Lists, searches, filters and sorts servers from configured hubs.</summary>
[Command("re.product/ss14.servers", Summary = "List Space Station 14 servers",
    PayloadType = "SS14ServerList",
    Description =
        "Reads every enabled hub, merges favorites and history and applies search, tag, region, "
        + "language, role-play, player-count and sort filters. A hub failure is a warning beside "
        + "the cached list, not an empty result.",
    Examples = new[]
    {
        "rl ss14 servers",
        "rl ss14 servers --search frontier --region eu_w --sort players",
        "rl ss14 servers --favorites",
        "rl ss14 servers --history --limit 10",
        "rl ss14 servers --offline",
    })]
public sealed class SS14ServersCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ServersInput>(service, "ss14.servers");

/// <summary>Input for the server listing.</summary>
public sealed record SS14ServersInput(
    [property: Option("--hub", help: "Only this hub id."), Completer(typeof(SS14HubCompleter))]
    string? Hub = null,
    [property: Option("--search", help: "Substring across name, description, address and tags.")]
    string? Search = null,
    [property: Option("--tag", help: "Exact tag, for example whitelist or 18+.")]
    string? Tag = null,
    [property: Option("--region", help: "Region tag code, for example eu_w or am_n_e.")]
    string? Region = null,
    [property: Option("--language", help: "Language tag code, for example en or de.")]
    string? Language = null,
    [property: Option("--rp", help: "Role-play level: none, low, med or high.")]
    string? RolePlay = null,
    [property: Option("--min-players", help: "Only servers with at least this many players.")]
    int? MinimumPlayers = null,
    [property: Flag("--favorites", help: "Only favorites.")]
    bool Favorites = false,
    [property: Flag("--history", help: "Only history entries.")]
    bool History = false,
    [property: Option("--sort", help: "players (default), name or address.")]
    string Sort = "players",
    [property: Option("--limit", help: "Maximum rows.")]
    int? Limit = null,
    [property: Flag("--refresh", help: "Bypass the five-minute hub snapshot.",
        Effect = ParamEffect.Network)]
    bool Refresh = false,
    [property: Flag("--offline", help: "Read favorites and history only; do not fetch a hub.")]
    bool Offline = false);

/// <summary>Shows one server's build, auth and privacy-policy metadata.</summary>
[Command("re.product/ss14.server", Summary = "Show one Space Station 14 server",
    PayloadType = "SS14ServerDetail",
    Examples = new[] { "rl ss14 server ss14://play.example:1212" })]
public sealed class SS14ServerCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ServerInput>(service, "ss14.server");

/// <summary>Input for one server detail.</summary>
public sealed record SS14ServerInput(
    [property: Argument("address", help: "An ss14:// or ss14s:// address.")]
    string Address,
    [property: Option("--hub", help: "Use this hub's info proxy when the server is unreachable.")]
    string? Hub = null);

/// <summary>Lists configured hubs.</summary>
[Command("re.product/ss14.hub.list", Summary = "List Space Station 14 hubs",
    PayloadType = "SS14HubList",
    Examples = new[] { "rl ss14 hub list" })]
public sealed class SS14HubListCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14HubListInput>(service, "ss14.hub.list");

/// <summary>Input for the hub list.</summary>
public sealed record SS14HubListInput();

/// <summary>Adds one user hub.</summary>
[Command("re.product/ss14.hub.add", Summary = "Add a Space Station 14 hub",
    PayloadType = "SS14HubRow",
    Examples = new[] { "rl ss14 hub add Community https://hub.example/api/" })]
public sealed class SS14HubAddCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14HubAddInput>(service, "ss14.hub.add");

/// <summary>Input for adding a hub.</summary>
public sealed record SS14HubAddInput(
    [property: Argument("name", help: "Display name.")]
    string Name,
    [property: Argument("url", help: "Hub base URL; /api/servers is appended.")]
    string Url);

/// <summary>Removes one user hub.</summary>
[Command("re.product/ss14.hub.remove", Summary = "Remove a Space Station 14 hub",
    PayloadType = "SS14HubRemoval",
    Examples = new[] { "rl ss14 hub remove community --yes" })]
public sealed class SS14HubRemoveCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14HubRemoveInput>(service, "ss14.hub.remove");

/// <summary>Input for removing a hub.</summary>
public sealed record SS14HubRemoveInput(
    [property: Argument("hub", help: "Hub id, name or URL."), Completer(typeof(SS14HubCompleter))]
    string Hub,
    [property: Flag("--yes", help: "Confirm removing the hub.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Adds one favorite server.</summary>
[Command("re.product/ss14.favorite.add", Summary = "Favorite a Space Station 14 server",
    PayloadType = "SS14FavoriteRow",
    Examples = new[] { "rl ss14 favorite add ss14://play.example:1212 --name Frontier" })]
public sealed class SS14FavoriteAddCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14FavoriteAddInput>(service, "ss14.favorite.add");

/// <summary>Input for adding a favorite.</summary>
public sealed record SS14FavoriteAddInput(
    [property: Argument("address", help: "An ss14:// or ss14s:// address."),
        Completer(typeof(SS14ServerCompleter))]
    string Address,
    [property: Option("--name", help: "A display name to remember.")]
    string? Name = null);

/// <summary>Removes one favorite server.</summary>
[Command("re.product/ss14.favorite.remove", Summary = "Remove a favorite server",
    PayloadType = "SS14FavoriteRemoval",
    Examples = new[] { "rl ss14 favorite remove ss14://play.example:1212 --yes" })]
public sealed class SS14FavoriteRemoveCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14FavoriteRemoveInput>(service, "ss14.favorite.remove");

/// <summary>Input for removing a favorite.</summary>
public sealed record SS14FavoriteRemoveInput(
    [property: Argument("address", help: "The favorite address."),
        Completer(typeof(SS14ServerCompleter))]
    string Address,
    [property: Flag("--yes", help: "Confirm removing the favorite.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Lists favorite servers.</summary>
[Command("re.product/ss14.favorite.list", Summary = "List favorite servers",
    PayloadType = "SS14FavoriteList",
    Examples = new[] { "rl ss14 favorite list" })]
public sealed class SS14FavoriteListCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14FavoriteListInput>(service, "ss14.favorite.list");

/// <summary>Input for listing favorites.</summary>
public sealed record SS14FavoriteListInput();

/// <summary>Lists recent connections.</summary>
[Command("re.product/ss14.history", Summary = "List recent Space Station 14 connections",
    PayloadType = "SS14HistoryList",
    Examples = new[] { "rl ss14 history", "rl ss14 history --limit 10" })]
public sealed class SS14HistoryCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14HistoryInput>(service, "ss14.history");

/// <summary>Input for history.</summary>
public sealed record SS14HistoryInput(
    [property: Option("--limit", help: "Maximum rows.")]
    int? Limit = null);

/// <summary>Clears connection history without touching favorites.</summary>
[Command("re.product/ss14.history.clear", Summary = "Clear Space Station 14 history",
    PayloadType = "SS14HistoryCleared",
    Examples = new[] { "rl ss14 history clear --yes" })]
public sealed class SS14HistoryClearCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14HistoryClearInput>(service, "ss14.history.clear");

/// <summary>Input for clearing history.</summary>
public sealed record SS14HistoryClearInput(
    [property: Flag("--yes", help: "Confirm clearing history.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Lists SS14 accounts without credentials.</summary>
[Command("re.product/ss14.account.list", Summary = "List Space Station 14 accounts",
    PayloadType = "SS14AccountList",
    Examples = new[] { "rl ss14 account list" })]
public sealed class SS14AccountListCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14AccountListInput>(service, "ss14.account.list");

/// <summary>Input for listing accounts.</summary>
public sealed record SS14AccountListInput();

/// <summary>Signs in to one SS14 account, prompting for the password.</summary>
[Command("re.product/ss14.account.add", Summary = "Sign in to a Space Station 14 account",
    PayloadType = "SS14AccountRow",
    Description =
        "Authenticates against the configured SS14 auth service, stores the token in the shared "
        + "secret vault and selects the account for SS14. The password is prompted and never "
        + "stored; --username is only the account hint.",
    Examples = new[] { "rl ss14 account add --username Player" })]
public sealed class SS14AccountAddCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14AccountAddInput>(service, "ss14.account.add");

/// <summary>Input for signing in.</summary>
public sealed record SS14AccountAddInput(
    [property: Option("--username", required: true, help: "The SS14 account username.")]
    string Username,
    [property: Option("--tfa", help: "The current two-factor code, when the account requires one.")]
    string? Tfa = null);

/// <summary>Selects one SS14 account for this game.</summary>
[Command("re.product/ss14.account.use", Summary = "Select a Space Station 14 account",
    PayloadType = "SS14AccountRow",
    Examples = new[] { "rl ss14 account use Player" })]
public sealed class SS14AccountUseCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14AccountUseInput>(service, "ss14.account.use");

/// <summary>Input for selecting an account.</summary>
public sealed record SS14AccountUseInput(
    [property: Argument("account", help: "Account id or username."),
        Completer(typeof(SS14AccountCompleter))]
    string Account);

/// <summary>Refreshes one SS14 account session.</summary>
[Command("re.product/ss14.account.refresh", Summary = "Refresh a Space Station 14 account",
    PayloadType = "SS14AccountRow",
    Examples = new[] { "rl ss14 account refresh Player" })]
public sealed class SS14AccountRefreshCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14AccountRefreshInput>(service, "ss14.account.refresh");

/// <summary>Input for refreshing an account.</summary>
public sealed record SS14AccountRefreshInput(
    [property: Argument("account", help: "Account id or username."),
        Completer(typeof(SS14AccountCompleter))]
    string Account);

/// <summary>Signs out and removes one SS14 account.</summary>
[Command("re.product/ss14.account.remove", Summary = "Remove a Space Station 14 account",
    PayloadType = "SS14AccountRemoval",
    Examples = new[] { "rl ss14 account remove Player --yes" })]
public sealed class SS14AccountRemoveCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14AccountRemoveInput>(service, "ss14.account.remove");

/// <summary>Input for removing an account.</summary>
public sealed record SS14AccountRemoveInput(
    [property: Argument("account", help: "Account id or username."),
        Completer(typeof(SS14AccountCompleter))]
    string Account,
    [property: Flag("--yes", help: "Confirm removing the account.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Lists installed Robust engine versions.</summary>
[Command("re.product/ss14.engine.list", Summary = "List installed Robust engines",
    PayloadType = "SS14EngineList",
    Examples = new[] { "rl ss14 engine list" })]
public sealed class SS14EngineListCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14EngineListInput>(service, "ss14.engine.list");

/// <summary>Input for listing engines.</summary>
public sealed record SS14EngineListInput();

/// <summary>Installs one Robust engine and any requested engine modules.</summary>
[Command("re.product/ss14.engine.install", Summary = "Install a Robust engine",
    PayloadType = "SS14EngineRow",
    Execution = CommandExecution.LongRunning,
    Description = "Downloads a published engine version and verifies its SHA-256 and Ed25519 "
        + "signature. Engine modules are resolved from the module manifest for that engine.",
    Examples = new[]
    {
        "rl ss14 engine install 298.0.0 --allow-download",
        "rl ss14 engine install 298.0.0 --module Robust.Client.WebView --allow-download",
    })]
public sealed class SS14EngineInstallCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14EngineInstallInput>(service, "ss14.engine.install");

/// <summary>Input for installing an engine.</summary>
public sealed record SS14EngineInstallInput(
    [property: Argument("version", help: "A Robust engine version."),
        Completer(typeof(SS14EngineCompleter))]
    string Version,
    [property: Option("--module", help: "Comma-separated engine module names.")]
    string? Module = null,
    [property: Flag("--allow-download", help: "Allow the engine/module download.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false);

/// <summary>Removes one installed engine.</summary>
[Command("re.product/ss14.engine.remove", Summary = "Remove a Robust engine",
    PayloadType = "SS14EngineRemoval",
    Examples = new[] { "rl ss14 engine remove 298.0.0 --yes" })]
public sealed class SS14EngineRemoveCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14EngineRemoveInput>(service, "ss14.engine.remove");

/// <summary>Input for removing an engine.</summary>
public sealed record SS14EngineRemoveInput(
    [property: Argument("version", help: "The installed engine version."),
        Completer(typeof(SS14EngineCompleter))]
    string Version,
    [property: Flag("--force", help: "Remove even when cached content references it.",
        Effect = ParamEffect.Delete)]
    bool Force = false,
    [property: Flag("--yes", help: "Confirm removing the engine.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Lists cached content versions.</summary>
[Command("re.product/ss14.content.list", Summary = "List cached SS14 content",
    PayloadType = "SS14ContentList",
    Examples = new[] { "rl ss14 content list" })]
public sealed class SS14ContentListCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ContentListInput>(service, "ss14.content.list");

/// <summary>Input for listing content.</summary>
public sealed record SS14ContentListInput();

/// <summary>Verifies the content database and optionally every blob.</summary>
[Command("re.product/ss14.content.verify", Summary = "Verify cached SS14 content",
    PayloadType = "SS14ContentVerifyView",
    Examples = new[] { "rl ss14 content verify", "rl ss14 content verify --deep" })]
public sealed class SS14ContentVerifyCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ContentVerifyInput>(service, "ss14.content.verify");

/// <summary>Input for content verification.</summary>
public sealed record SS14ContentVerifyInput(
    [property: Flag("--deep", help: "Re-hash every content blob.")]
    bool Deep = false);

/// <summary>Culls old content versions and orphaned blobs.</summary>
[Command("re.product/ss14.content.clean", Summary = "Clean cached SS14 content",
    PayloadType = "SS14ContentCleanView",
    Examples = new[] { "rl ss14 content clean --keep 4 --yes" })]
public sealed class SS14ContentCleanCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ContentCleanInput>(service, "ss14.content.clean");

/// <summary>Input for content cleanup.</summary>
public sealed record SS14ContentCleanInput(
    [property: Option("--keep", help: "Newest versions to keep; defaults to 8.")]
    int Keep = 8,
    [property: Flag("--yes", help: "Confirm deleting cached content.", Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Shows disk usage for engines, content and cache.</summary>
[Command("re.product/ss14.storage", Summary = "Show Space Station 14 disk usage",
    PayloadType = "SS14StorageView",
    Examples = new[] { "rl ss14 storage" })]
public sealed class SS14StorageCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14StorageInput>(service, "ss14.storage");

/// <summary>Input for storage inspection.</summary>
public sealed record SS14StorageInput();

/// <summary>Connects to a server, installing its engine and content after consent.</summary>
[Command("re.product/ss14.play", Summary = "Play Space Station 14",
    PayloadType = "SS14PlayView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Resolves the server's engine and content, verifies their signatures, prompts for privacy "
        + "policy acceptance when the version changed, and supervises the engine. Without "
        + "--allow-launch it prints the plan; without --allow-download it never downloads.",
    Examples = new[]
    {
        "rl ss14 play ss14://play.example:1212",
        "rl ss14 play ss14://play.example:1212 --allow-download --allow-launch",
        "rl ss14 play ss14://play.example:1212 --anonymous --allow-launch",
    })]
public sealed class SS14PlayCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14PlayInput>(service, "ss14.play");

/// <summary>Input for Play.</summary>
public sealed record SS14PlayInput(
    [property: Argument("address", help: "An ss14:// or ss14s:// server address."),
        Completer(typeof(SS14ServerCompleter))]
    string Address,
    [property: Option("--account", help: "The SS14 account id or username."),
        Completer(typeof(SS14AccountCompleter))]
    string? Account = null,
    [property: Option("--args", help: "Extra engine arguments, space-separated. Quote the value.")]
    string? Args = null,
    [property: Option("--redial-reason", help: "The reason text from a redial handoff.")]
    string? RedialReason = null,
    [property: Flag("--anonymous", help: "Do not use the selected account for this server.")]
    bool Anonymous = false,
    [property: Flag("--accept-policy", help: "Accept the server's current privacy policy.",
        Effect = ParamEffect.Write)]
    bool AcceptPolicy = false,
    [property: Flag("--allow-download", help: "Allow engine and content downloads.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--allow-launch", help: "Actually start the engine.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Opens a local content bundle or replay.</summary>
[Command("re.product/ss14.bundle", Summary = "Open a Space Station 14 content bundle",
    PayloadType = "SS14BundleView",
    Execution = CommandExecution.LongRunning,
    Description =
        "Reads rt_content_bundle.json, resolves the historical engine and either ingests the "
        + "bundle or overlays it on its base build. Without --allow-launch it only inspects.",
    Examples = new[]
    {
        "rl ss14 bundle replay.zip",
        "rl ss14 bundle replay.zip --allow-download --allow-launch",
    })]
public sealed class SS14BundleCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14BundleInput>(service, "ss14.bundle");

/// <summary>Input for a content bundle.</summary>
public sealed record SS14BundleInput(
    [property: Argument("path", help: "A content bundle zip.", Control = ParamControl.File)]
    string Path,
    [property: Flag("--allow-download", help: "Allow base-build content downloads.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--allow-launch", help: "Actually start the engine.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Option("--account", help: "The SS14 account id or username."),
        Completer(typeof(SS14AccountCompleter))]
    string? Account = null);

/// <summary>Handles the engine's redial command queue.</summary>
[Command("re.product/ss14.redial", Summary = "Hand a Space Station 14 redial to the launcher",
    PayloadType = "SS14RedialView",
    Visibility = CommandVisibility.Hidden,
    Description =
        "Internal handoff invoked by the engine through SS14_LAUNCHER_PATH. It decodes the robust "
        + "C/R command tokens from the raw arguments after -- and starts the next supervised play "
        + "after the old client exits.",
    Examples = new[] { "rl ss14 redial -- :RedialWait C... R..." })]
public sealed class SS14RedialCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14RedialInput>(service, "ss14.redial");

/// <summary>Input for redial: the engine's own argument tail after <c>--</c>.</summary>
public sealed record SS14RedialInput(
    [property: Passthrough] string[] Arguments);

/// <summary>Runs the built-in engine host. Used only as a launch child.</summary>
[Command("re.product/ss14.client", Summary = "Run the built-in SS14 engine host",
    PayloadType = "SS14ClientView",
    Visibility = CommandVisibility.Hidden,
    Execution = CommandExecution.LongRunning,
    Stability = Stability.Experimental,
    Description =
        "Internal launch child: verifies and mounts the engine named by the launch environment, "
        + "then runs Robust.Client in this process. It is not a user-facing command.",
    Examples = new[] { "rl ss14 client" })]
public sealed class SS14ClientCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14ClientInput>(service, "ss14.client");

/// <summary>Input for the engine host.</summary>
public sealed record SS14ClientInput();

/// <summary>Reads the local SS14 diagnostic snapshot.</summary>
[Command("re.product/ss14.doctor", Summary = "Diagnose Space Station 14",
    PayloadType = "SS14DoctorView",
    Examples = new[] { "rl ss14 doctor" })]
public sealed class SS14DoctorCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14DoctorInput>(service, "ss14.doctor");

/// <summary>Input for the local doctor.</summary>
public sealed record SS14DoctorInput();

/// <summary>Shows or changes extra launch arguments.</summary>
[Command("re.product/ss14.settings", Summary = "Show or set extra SS14 engine arguments",
    PayloadType = "SS14SettingsView",
    Examples = new[]
    {
        "rl ss14 settings",
        "rl ss14 settings --extra-args \"--cvar display.window.mode=fullscreen\"",
        "rl ss14 settings --clear",
    })]
public sealed class SS14SettingsCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14SettingsInput>(service, "ss14.settings");

/// <summary>Input for settings.</summary>
public sealed record SS14SettingsInput(
    [property: Option("--extra-args", help: "Extra engine arguments appended to every launch.")]
    string? ExtraArgs = null,
    [property: Flag("--clear", help: "Remove the stored extra arguments.",
        Effect = ParamEffect.Write)]
    bool Clear = false);

/// <summary>Registers every SS14 command.</summary>
public static class SS14CommandRegistration
{
    /// <summary>Adds the command surface to a plugin.</summary>
    public static void AddSS14Commands(this IPluginBuilder builder)
    {
        builder.AddCommand<SS14StatusCommand, SS14StatusInput, ProductCommandResult>();
        builder.AddCommand<SS14ServersCommand, SS14ServersInput, ProductCommandResult>();
        builder.AddCommand<SS14ServerCommand, SS14ServerInput, ProductCommandResult>();
        builder.AddCommand<SS14HubListCommand, SS14HubListInput, ProductCommandResult>();
        builder.AddCommand<SS14HubAddCommand, SS14HubAddInput, ProductCommandResult>();
        builder.AddCommand<SS14HubRemoveCommand, SS14HubRemoveInput, ProductCommandResult>();
        builder.AddCommand<SS14FavoriteAddCommand, SS14FavoriteAddInput, ProductCommandResult>();
        builder.AddCommand<SS14FavoriteRemoveCommand, SS14FavoriteRemoveInput, ProductCommandResult>();
        builder.AddCommand<SS14FavoriteListCommand, SS14FavoriteListInput, ProductCommandResult>();
        builder.AddCommand<SS14HistoryCommand, SS14HistoryInput, ProductCommandResult>();
        builder.AddCommand<SS14HistoryClearCommand, SS14HistoryClearInput, ProductCommandResult>();
        builder.AddCommand<SS14AccountListCommand, SS14AccountListInput, ProductCommandResult>();
        builder.AddCommand<SS14AccountAddCommand, SS14AccountAddInput, ProductCommandResult>();
        builder.AddCommand<SS14AccountUseCommand, SS14AccountUseInput, ProductCommandResult>();
        builder.AddCommand<SS14AccountRefreshCommand, SS14AccountRefreshInput, ProductCommandResult>();
        builder.AddCommand<SS14AccountRemoveCommand, SS14AccountRemoveInput, ProductCommandResult>();
        builder.AddCommand<SS14EngineListCommand, SS14EngineListInput, ProductCommandResult>();
        builder.AddCommand<SS14EngineInstallCommand, SS14EngineInstallInput, ProductCommandResult>();
        builder.AddCommand<SS14EngineRemoveCommand, SS14EngineRemoveInput, ProductCommandResult>();
        builder.AddCommand<SS14ContentListCommand, SS14ContentListInput, ProductCommandResult>();
        builder.AddCommand<SS14ContentVerifyCommand, SS14ContentVerifyInput, ProductCommandResult>();
        builder.AddCommand<SS14ContentCleanCommand, SS14ContentCleanInput, ProductCommandResult>();
        builder.AddCommand<SS14StorageCommand, SS14StorageInput, ProductCommandResult>();
        builder.AddCommand<SS14PlayCommand, SS14PlayInput, ProductCommandResult>();
        builder.AddCommand<SS14BundleCommand, SS14BundleInput, ProductCommandResult>();
        builder.AddCommand<SS14RedialCommand, SS14RedialInput, ProductCommandResult>();
        builder.AddCommand<SS14ClientCommand, SS14ClientInput, ProductCommandResult>();
        builder.AddCommand<SS14SessionsCommand, SS14SessionsInput, ProductCommandResult>();
        builder.AddCommand<SS14StopCommand, SS14StopInput, ProductCommandResult>();
        builder.AddCommand<SS14LogsCommand, SS14LogsInput, ProductCommandResult>();
        builder.AddCommand<SS14RepairCommand, SS14RepairInput, ProductCommandResult>();
        builder.AddCommand<SS14DoctorCommand, SS14DoctorInput, ProductCommandResult>();
        builder.AddCommand<SS14SettingsCommand, SS14SettingsInput, ProductCommandResult>();
    }
}

/// <summary>Lists live engine sessions recorded by the content store.</summary>
[Command("re.product/ss14.sessions", Summary = "List running Space Station 14 sessions",
    PayloadType = "SS14SessionList",
    Examples = new[] { "rl ss14 sessions" })]
public sealed class SS14SessionsCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14SessionsInput>(service, "ss14.sessions");

/// <summary>Input for session listing.</summary>
public sealed record SS14SessionsInput();

/// <summary>Stops one or every recorded SS14 session.</summary>
[Command("re.product/ss14.stop", Summary = "Stop a running Space Station 14 session",
    PayloadType = "SS14StopView",
    Examples = new[] { "rl ss14 stop --pid 1234 --yes", "rl ss14 stop --all --yes" })]
public sealed class SS14StopCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14StopInput>(service, "ss14.stop");

/// <summary>Input for stopping sessions.</summary>
public sealed record SS14StopInput(
    [property: Option("--pid", help: "The recorded process id to stop.")]
    int? Pid = null,
    [property: Flag("--all", help: "Stop every recorded session.", Effect = ParamEffect.Process)]
    bool All = false,
    [property: Flag("--yes", help: "Confirm stopping the process.", Effect = ParamEffect.Process)]
    bool Yes = false);

/// <summary>Shows the newest engine client log.</summary>
[Command("re.product/ss14.logs", Summary = "Show a Space Station 14 client log",
    PayloadType = "SS14LogView",
    Examples = new[] { "rl ss14 logs", "rl ss14 logs --tail 50" })]
public sealed class SS14LogsCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14LogsInput>(service, "ss14.logs");

/// <summary>Input for logs.</summary>
public sealed record SS14LogsInput(
    [property: Option("--name", help: "A log file name; defaults to the newest.")]
    string? Name = null,
    [property: Option("--tail", help: "Lines from the end; defaults to 200.")]
    int Tail = 200);

/// <summary>Repairs engine archives and content blobs that no longer verify.</summary>
[Command("re.product/ss14.repair", Summary = "Repair Space Station 14 state",
    PayloadType = "SS14RepairView",
    Description =
        "Re-hashes engines and content, removes damaged state so the next play re-downloads it, "
        + "and removes orphaned blobs. A damaged SQLite file itself is reported, never replaced.",
    Examples = new[] { "rl ss14 repair --yes" })]
public sealed class SS14RepairCommand(ISS14Operations service)
    : ProductCommand<ISS14Operations, SS14RepairInput>(service, "ss14.repair");

/// <summary>Input for repair.</summary>
public sealed record SS14RepairInput(
    [property: Flag("--shallow", help: "Skip blob re-hashing.")]
    bool Shallow = false,
    [property: Flag("--yes", help: "Confirm deleting damaged state.", Effect = ParamEffect.Delete)]
    bool Yes = false);
