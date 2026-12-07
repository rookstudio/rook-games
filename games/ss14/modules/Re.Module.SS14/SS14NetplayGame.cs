using Re.Abi;
using Re.Eco.SS14;
using Re.Module.Sdk;

namespace Re.Module.SS14;

/// <summary>Space Station 14's netplay adapter. The server is started outside the launcher, so
/// there is no LAN beacon to discover; a guest join hands the local proxy address to the shipping
/// <c>rl ss14 play</c> path, which opens the client against that address.</summary>
internal sealed class SS14NetplayGame(Func<Uri, bool> spawn) : INetplayGame
{
    internal const string Id = "ss14";

    private const string AddressHint = "rl ss14 play ss14://<host>:<port> --allow-launch";

    /// <inheritdoc />
    public string GameId => Id;

    /// <summary>SS14 has no local host presence to detect: the server process is started by the
    /// player or a dedicated host, never by this adapter.</summary>
    public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
        Task.FromResult<NetplayHostEndpoint?>(null);

    /// <inheritdoc />
    public Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // The instance is deliberately ignored: joining reuses the installed client and needs no
        // per-launch profile switch, only the proxy address.
        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
        {
            return Task.FromResult(new NetplayJoinResult(
                false,
                "The netplay join needs a non-empty host and a port between 1 and 65535.",
                AddressHint));
        }

        var text = $"ss14://{host}:{port}";
        if (!SS14Uris.TryParse(text, out var address))
        {
            return Task.FromResult(new NetplayJoinResult(
                false,
                $"'{text}' is not a valid ss14:// server address.",
                AddressHint));
        }

        var connect = address.Uri;
        var spawned = spawn(connect);
        return Task.FromResult(new NetplayJoinResult(
            spawned,
            spawned ? null : "The SS14 client could not be started.",
            spawned ? null : $"rl ss14 play {address.Value} --allow-launch"));
    }
}
