using Re.Abi;
using Re.Eco.Minecraft;
using Re.Module.Sdk;

namespace Re.Module.Minecraft;

/// <summary>Minecraft's netplay adapter. Host discovery reads the LAN beacon the game itself emits;
/// guest launch reuses the product launch path with a per-launch local address override.</summary>
internal sealed class MinecraftNetplayGame(MinecraftProductPlugin product) : INetplayGame
{
    internal const string Id = "minecraft";

    public string GameId => Id;

    public async Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct)
    {
        var port = await MinecraftLanBeacon.FindLocalWorldAsync(ct).ConfigureAwait(false);
        return port is { } value ? new NetplayHostEndpoint(value) : null;
    }

    public Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct) =>
        product.LaunchJoinAsync(instance, host, port, context, ct);
}
