using System.ComponentModel;
using System.Diagnostics;

namespace Re.Eco.Terraria;

/// <summary>Whether tModLoader is running. Mod enablement writes <c>enabled.json</c>, which the
/// game rewrites on startup and exit, so an edit during a session can be lost silently.</summary>
public static class TerrariaProcess
{
    /// <summary>The process names tModLoader uses on the supported platforms.</summary>
    /// <summary>The process names tModLoader uses on the supported platforms.</summary>
    public static readonly IReadOnlyList<string> Names = ["tModLoader", "tmodloader"];

    /// <summary>True when a tModLoader process is visible to this account.</summary>
    public static bool IsRunning()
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
