using System.ComponentModel;
using System.Diagnostics;
using Re.GameKit;
using Re.Platform;

namespace Re.Eco.Terraria;

/// <summary>Whether tModLoader is running. Mod enablement writes <c>enabled.json</c>, which the
/// game rewrites on startup and exit, so an edit during a session can be lost silently.</summary>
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

    /// <summary>The process identity for one edition, used by external play-session watching.</summary>
    public static ProcessQuerySpec QueryFor(TerrariaEdition edition) =>
        edition == TerrariaEdition.Vanilla ? VanillaQuery : Query;

    /// <summary>True when a tModLoader process is visible. A null query uses the local process
    /// table fallback for standalone callers; every module path passes the host seam.</summary>
    public static bool IsRunning(IProcessQuery? processes = null)
    {
        if (processes is not null)
            return ProcessProbe.IsRunning(processes, Query);
        return IsRunningLocally();
    }

    private static bool IsRunningLocally()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (Names.Any(name => string.Equals(
                        process.ProcessName, name, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // The process exited or is not inspectable by this account.
            }
        }
        return false;
    }
}
