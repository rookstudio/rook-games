using System.ComponentModel;
using System.Diagnostics;

namespace Re.Eco.Drg;

/// <summary>A write into the game install was refused because a DRG client is visible.</summary>
public sealed class DrgGameRunningException(string message) : InvalidOperationException(message);

/// <summary>Whether a DRG client is running. Every write into the install refuses while it is.</summary>
public static class DrgProcess
{
    /// <summary>True when any known DRG process name is visible to this account.</summary>
    public static bool IsRunning()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (IsGameProcessName(process.ProcessName))
                    return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException
                or Win32Exception)
            {
                // The process exited or is not inspectable by this account.
            }
        }
        return false;
    }

    /// <summary>Whether a process name belongs to a DRG client.</summary>
    public static bool IsGameProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var stem = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;
        return DrgSteam.ProcessNames.Any(candidate => string.Equals(
            stem,
            candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? candidate[..^4]
                : candidate,
            StringComparison.OrdinalIgnoreCase));
    }
}
