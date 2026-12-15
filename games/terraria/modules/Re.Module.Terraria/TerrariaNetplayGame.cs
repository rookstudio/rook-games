using System.Globalization;
using Re.Abi;
using Re.Eco.Terraria;
using Re.Module.Sdk;

namespace Re.Module.Terraria;

/// <summary>Terraria's netplay adapter. The game emits no LAN beacon, so hosting needs an explicit
/// port; a guest join reuses the Steam launch path with Terraria's documented
/// <c>-join &lt;host&gt; -port &lt;port&gt;</c> command-line pair.</summary>
internal sealed class TerrariaNetplayGame(
    Func<CancellationToken, Task<TerrariaStatus>> status,
    Func<TerrariaEdition, IReadOnlyList<string>, CancellationToken, Task<TerrariaActionResult>> launch)
    : INetplayGame
{
    internal const string Id = "terraria";

    internal const string PlayNext = "rl terraria play --allow-launch";

    /// <inheritdoc />
    public string GameId => Id;

    /// <summary>Terraria has no LAN discovery surface: a host is started by the player and its
    /// port must be supplied explicitly rather than probed.</summary>
    public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct) =>
        Task.FromResult<NetplayHostEndpoint?>(null);

    /// <inheritdoc />
    public async Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        var snapshot = await status(ct).ConfigureAwait(false);
        if (!TrySelectEdition(instance, snapshot, out var edition))
        {
            return new NetplayJoinResult(
                false,
                $"Unknown Terraria edition '{instance}'. Use 'vanilla' or 'tmodloader'.",
                PlayNext);
        }

        if (Refusal(snapshot, edition) is { } refusal)
            return new NetplayJoinResult(false, refusal.Error, refusal.Next);

        var result = await launch(
            edition,
            ["-join", host, "-port", port.ToString(CultureInfo.InvariantCulture)],
            ct).ConfigureAwait(false);

        if (result.Accepted && result.LaunchOutcome == TerrariaLaunchOutcome.ExternalHandoff)
            return new NetplayJoinResult(true);

        return new NetplayJoinResult(
            false,
            string.IsNullOrWhiteSpace(result.Error)
                ? "Steam refused the Terraria launch request."
                : result.Error,
            result.InstallCommand ?? PlayNext);
    }

    /// <summary>A null or empty instance means "whatever the module would play next"; an explicit
    /// instance must be one of the two supported editions and is never silently remapped.</summary>
    private static bool TrySelectEdition(
        string? instance,
        TerrariaStatus snapshot,
        out TerrariaEdition edition)
    {
        if (string.IsNullOrWhiteSpace(instance))
        {
            edition = snapshot.PreferredEdition;
            return true;
        }

        switch (instance.Trim().ToLowerInvariant())
        {
            case "vanilla" or "terraria":
                edition = TerrariaEdition.Vanilla;
                return true;
            case "tmodloader" or "tml":
                edition = TerrariaEdition.TModLoader;
                return true;
            default:
                edition = default;
                return false;
        }
    }

    /// <summary>Refuses before handing anything to Steam when the selected app cannot start a
    /// session, using the same vocabulary as the module's Play path.</summary>
    private static (string Error, string Next)? Refusal(
        TerrariaStatus snapshot,
        TerrariaEdition edition)
    {
        if (!snapshot.SteamFound)
        {
            return (
                "Steam was not found. This game is supported only through Steam.",
                snapshot.Next);
        }

        var app = edition == TerrariaEdition.Vanilla ? snapshot.Vanilla : snapshot.TModLoader;
        var vanillaInstalled = snapshot.Vanilla.Installed;
        if (edition == TerrariaEdition.TModLoader && !vanillaInstalled)
        {
            return (
                "tModLoader needs the vanilla Terraria app files; Steam has not installed "
                    + "Terraria.",
                TerrariaGame.InstallCommand(TerrariaEdition.TModLoader));
        }

        if (!app.Installed)
        {
            return (
                $"{TerrariaSteam.DisplayName(edition)} is not installed in Steam.",
                TerrariaGame.InstallCommand(edition));
        }

        if (edition == TerrariaEdition.TModLoader && !snapshot.TModLoaderPlayable)
        {
            return (
                "tModLoader is installed; its first launch must finish the runtime bootstrap "
                    + "before a netplay join can work.",
                TerrariaGame.PlayCommand(TerrariaEdition.TModLoader));
        }

        return null;
    }
}
