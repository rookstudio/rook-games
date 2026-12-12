using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Minecraft;

/// <summary>The local Minecraft server list: the entries <c>servers.dat</c> writes, with the icon
/// and any newer game field preserved on every edit.</summary>
internal interface IServerOperations : IProductOperations;

/// <summary>Lists the servers of an instance.</summary>
[Command("re.product/minecraft.server.list", Summary = "List Minecraft servers",
    PayloadType = "MinecraftServerListView",
    Description =
        "List the entries in an instance's servers.dat, including hidden servers and whether an "
        + "icon or accepted server textures are recorded.",
    Examples = new[] { "rl minecraft server list", "rl minecraft server list --instance MyPack" })]
internal sealed class ServerListCommand(IServerOperations service)
    : ProductCommand<IServerOperations, ServerListInput>(service, "server.list");

/// <summary>Input for listing servers.</summary>
public sealed record ServerListInput(
    [property: Option("--instance", help:
        "Instance whose server list to read (name or id); defaults to the selected instance."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Adds one server to an instance's list.</summary>
[Command("re.product/minecraft.server.add", Summary = "Add a Minecraft server",
    PayloadType = "MinecraftServerChangeView",
    Description =
        "Add a server to an instance's servers.dat. The address is host, host:port or [v6]:port; "
        + "the port defaults to 25565. Names are unique ignoring case. Use --port only when the "
        + "address does not already name a port.",
    Examples = new[]
    {
        "rl minecraft server add Survival play.example.com",
        "rl minecraft server add Creative example.com:25566 --hidden",
        "rl minecraft server add Local [::1]:25565 --accept-textures",
    })]
internal sealed class ServerAddCommand(IServerOperations service)
    : ProductCommand<IServerOperations, ServerAddInput>(service, "server.add");

/// <summary>Input for adding a server.</summary>
public sealed record ServerAddInput(
    [property: Argument("name", help: "Display name of the server.")]
    string Name,
    [property: Argument("address", help: "host, host:port or [v6]:port.")]
    string Address,
    [property: Option("--port", help:
        "Port when the address does not carry one (default 25565).", Effect = ParamEffect.Write)]
    int? Port = null,
    [property: Flag("--hidden", help: "Hide the server in the game's server list.",
        Effect = ParamEffect.Write)]
    bool Hidden = false,
    [property: Flag("--accept-textures", help:
        "Accept the server's resource pack without prompting.", Effect = ParamEffect.Write)]
    bool AcceptTextures = false,
    [property: Option("--instance", help: "Instance to add the server to; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>Removes one server by name or address.</summary>
[Command("re.product/minecraft.server.remove", Summary = "Remove a Minecraft server",
    PayloadType = "MinecraftServerChangeView",
    Description = "Remove a server from an instance's servers.dat. Refuses without --yes.",
    Examples = new[]
    {
        "rl minecraft server remove Survival --yes",
        "rl minecraft server remove play.example.com --yes --instance MyPack",
    })]
internal sealed class ServerRemoveCommand(IServerOperations service)
    : ProductCommand<IServerOperations, ServerRemoveInput>(service, "server.remove");

/// <summary>Input for removing a server.</summary>
public sealed record ServerRemoveInput(
    [property: Argument("name", help: "Server name or address to remove.")]
    string Target,
    [property: Flag("--yes", help: "Confirm the removal; the command refuses without it.",
        Effect = ParamEffect.Delete)]
    bool Confirmed = false,
    [property: Option("--instance", help: "Instance that owns the server list; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

/// <summary>One server in the typed listing.</summary>
internal sealed record MinecraftServerView(
    string Name,
    string Address,
    string Host,
    int Port,
    bool Hidden,
    bool AcceptTextures,
    bool HasIcon);

/// <summary>The servers of one instance.</summary>
internal sealed record MinecraftServerListView(
    string Instance,
    string File,
    IReadOnlyList<MinecraftServerView> Servers);

/// <summary>The server one mutation added or removed.</summary>
internal sealed record MinecraftServerChangeView(
    string Instance,
    string File,
    string Name,
    string Address,
    bool Hidden,
    bool AcceptTextures,
    int Count);
