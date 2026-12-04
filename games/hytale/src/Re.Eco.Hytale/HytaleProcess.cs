using System.Diagnostics;

namespace Re.Eco.Hytale;

/// <summary>Best-effort detection of a running Hytale client. The launcher refuses a second launch
/// of the same game tree because the client is not designed to share one UserData root.</summary>
public static class HytaleProcess
{
    /// <summary>Whether any process named HytaleClient is visible to this user.</summary>
    public static bool IsRunning()
    {
        try
        {
            foreach (var process in Process.GetProcessesByName("HytaleClient"))
            {
                using (process)
                {
                    return true;
                }
            }
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
            or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            // Process visibility is an operating-system policy. An unreadable process table is
            // not evidence that no game runs, but it is also not a reason to fail a status read.
        }

        return false;
    }
}
