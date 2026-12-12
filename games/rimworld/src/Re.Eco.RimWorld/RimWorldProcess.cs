using System.ComponentModel;
using System.Diagnostics;

namespace Re.Eco.RimWorld;

/// <summary>Detects a running RimWorld process. Mod and configuration writes are refused while the
/// game runs because RimWorld rewrites <c>ModsConfig.xml</c> on startup and exit.</summary>
public static class RimWorldProcess
{
    /// <summary>Process names RimWorld uses on the supported platforms.</summary>
    public static readonly IReadOnlyList<string> Names =
        ["RimWorldMac", "RimWorldLinux", "RimWorldWin64", "RimWorld", "RimWorldWin"];

    /// <summary>True when a RimWorld process is visible to this account.</summary>
    public static bool IsRunning()
    {
        if (OperatingSystem.IsLinux() && ProbeProc())
            return true;
        try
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
                finally
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            // Process enumeration is unavailable; report only what /proc already proved.
        }
        return false;
    }

    private static bool ProbeProc()
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories("/proc"))
            {
                var name = Path.GetFileName(directory);
                if (name.Length == 0 || !name.All(char.IsAsciiDigit))
                    continue;
                var comm = Path.Combine(directory, "comm");
                try
                {
                    if (!File.Exists(comm))
                        continue;
                    var processName = File.ReadAllText(comm).Trim();
                    if (Names.Any(candidate => string.Equals(
                            processName, candidate, StringComparison.OrdinalIgnoreCase)))
                        return true;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException)
                {
                    // The process exited between enumeration and the read.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        return false;
    }
}
