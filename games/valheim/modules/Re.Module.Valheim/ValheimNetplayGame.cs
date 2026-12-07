using System.Globalization;
using Re.Abi;
using Re.Eco.Valheim;
using Re.Module.Sdk;

namespace Re.Module.Valheim;

/// <summary>Valheim's netplay adapter. The game has no LAN beacon, so hosting is an explicit
/// dedicated-server port and <see cref="DiscoverHostAsync"/> reports nothing. A guest launch hands
/// the documented Steam argument pair <c>+connect &lt;host&gt;:&lt;port&gt;</c> to the client; the
/// module cannot choose a profile per launch, so it always uses the active one.</summary>
internal sealed class ValheimNetplayGame(
    Func<bool, IReadOnlyList<string>, CancellationToken, Task<ValheimLaunchResult>> launch)
    : INetplayGame
{
    internal const string Id = "valheim";

    private const string Next = "rl valheim status";

    private readonly Func<bool, IReadOnlyList<string>, CancellationToken, Task<ValheimLaunchResult>>
        _launch = launch ?? throw new ArgumentNullException(nameof(launch));

    public string GameId => Id;

    public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
        Task.FromResult<NetplayHostEndpoint?>(null);

    public async Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

        // The module has no per-launch profile switch; a named instance would silently change
        // nothing, so the active profile stays in force.
        _ = instance;

        IReadOnlyList<string> arguments =
            ["+connect", $"{host}:{port.ToString(CultureInfo.InvariantCulture)}"];

        var result = await _launch(true, arguments, ct).ConfigureAwait(false);
        var started = result.Accepted && !result.Preview;
        return started
            ? new NetplayJoinResult(true, null, result.Next ?? result.Warning ?? Next)
            : new NetplayJoinResult(
                false,
                result.Error ?? result.Warning,
                result.Next ?? Next);
    }
}
