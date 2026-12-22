using Re.GameKit;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>Whether tModLoader is running and what the Steam client is doing. Mod enablement
/// writes <c>enabled.json</c>, which the game rewrites on startup and exit, so an edit during a
/// session can be lost silently. Both checks use the host-owned process query seam; there is no
/// ambient process-table fallback.</summary>
public static class TerrariaProcess
{
    /// <summary>The process names tModLoader uses on the supported platforms.</summary>
    public static readonly IReadOnlyList<string> Names = ["tModLoader", "tmodloader"];

    /// <summary>The vanilla Terraria process name on the supported platforms.</summary>
    public static readonly IReadOnlyList<string> VanillaNames = ["Terraria"];

    /// <summary>Runtime-hosted identities: steam launches the managed build as
    /// <c>dotnet tModLoader.dll</c>, whose process name is the runtime, not the game.</summary>
    public static readonly IReadOnlyList<ProcessCommandLineMatch> CommandLines =
    [
        new ProcessCommandLineMatch(["dotnet", "dotnet.exe"], ["tModLoader.dll"]),
    ];

    /// <summary>The full process identity query, shared by every running check so a managed
    /// launch is visible exactly like a native one.</summary>
    public static ProcessQuerySpec Query { get; } = new(Names, CommandLines);

    private static readonly ProcessQuerySpec VanillaQuery = new(VanillaNames);

    private static readonly ProcessQuerySpec SteamQuery = new(["steam"]);

    /// <summary>The process identity for one edition, used by external play-session watching.</summary>
    public static ProcessQuerySpec QueryFor(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? VanillaQuery : Query;

    /// <summary>True when a tModLoader process is visible through the host query. Without a host
    /// query no process is assumed running; the module never enumerates the ambient process
    /// table.</summary>
    public static bool IsRunning(IProcessQuery? processes = null) =>
        processes is not null && ProcessProbe.IsRunning(processes, Query);

    /// <summary>The Steam client state reported by the host process query. A missing host query
    /// is an explicit unknown instead of reading Steam's pid file or process table directly.</summary>
    public static SteamClientState ClientState(
        string? steamRoot,
        IProcessQuery? processes = null)
    {
        if (string.IsNullOrWhiteSpace(steamRoot))
            return SteamClientState.NotRunning("Steam is not installed.");
        if (processes is null)
        {
            return SteamClientState.NotRunning(
                "Steam client state is unknown without a host process query.");
        }

        var result = processes.Find(SteamQuery);
        if (!result.Running || result.ProcessIds.Count == 0)
            return SteamClientState.NotRunning("Steam is not running.");
        var pid = result.ProcessIds[0];
        return new SteamClientState(true, pid, $"Running (pid {pid}).");
    }
}
