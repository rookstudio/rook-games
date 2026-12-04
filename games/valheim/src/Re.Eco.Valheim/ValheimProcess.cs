using System.ComponentModel;
using System.Diagnostics;

namespace Re.Eco.Valheim;

/// <summary>Whether Valheim is running. Loader installation, profile activation and mod removal
/// all refuse while the process is alive.</summary>
public static class ValheimProcess
{
    /// <summary>The process names the local launch and status surface share.</summary>
    public static readonly IReadOnlyList<string> Names =
    [
        "valheim",
        "valheim.x86_64",
        "valheim.exe",
        "Valheim",
    ];

    /// <summary>True when a Valheim client process is visible to this account.</summary>
    public static bool IsRunning()
    {
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (IsGameProcessName(process.ProcessName))
                    return true;
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // The process exited or is not inspectable by this account.
            }
        }
        return false;
    }

    /// <summary>Whether a process name is one of Valheim's client names.</summary>
    public static bool IsGameProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var stem = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4]
            : name;
        return Names.Any(candidate => string.Equals(
            stem, candidate, StringComparison.OrdinalIgnoreCase));
    }
}
