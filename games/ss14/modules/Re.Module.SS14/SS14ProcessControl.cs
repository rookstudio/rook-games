using System.Diagnostics;
using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>Explicit user-requested process control. A recorded PID is only signalled when its
/// main module still matches the path the content database recorded, so a recycled PID is never
/// killed by accident.</summary>
internal static class SS14ProcessControl
{
    public static bool Stop(SS14RunningSession session)
    {
        try
        {
            using var process = Process.GetProcessById(session.ProcessId);
            if (process.HasExited)
                return false;
            if (!string.IsNullOrWhiteSpace(session.MainModule))
            {
                try
                {
                    if (!string.Equals(
                        process.MainModule?.FileName,
                        session.MainModule,
                        StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    return false;
                }
            }
            process.Kill(entireProcessTree: false);
            process.WaitForExit(2000);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return false;
        }
    }
}
