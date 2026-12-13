namespace Re.Eco.Drg;

/// <summary>The last native-hook result read from <c>mint_hook.log</c>.</summary>
public sealed record DrgHookLogState(DrgCheckStatus Status, string Detail, string? Fix = null);

/// <summary>Reads the native hook's own log. The hook writes it next to the proxy DLL; a missing
/// log is normal before the first hook attempt, while an ERROR or failed line means the game would
/// show its hook warning slide-in on the next launch.</summary>
public static class DrgHookLog
{
    /// <summary>Inspects one hook log; null means no integration is installed.</summary>
    public static DrgHookLogState Inspect(string? path, bool integrationInstalled)
    {
        if (path is null || !File.Exists(path))
        {
            return integrationInstalled
                ? new DrgHookLogState(
                    DrgCheckStatus.Warning,
                    "No mint_hook.log yet; launch the game once through rl drg play.",
                    "rl drg play --allow-launch")
                : new DrgHookLogState(DrgCheckStatus.Pass, "No integration is installed.");
        }
        try
        {
            var lines = File.ReadLines(path).TakeLast(80).ToArray();
            var failure = lines.FirstOrDefault(line =>
                line.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
                || line.Contains("failed", StringComparison.OrdinalIgnoreCase));
            if (failure is not null)
            {
                return new DrgHookLogState(
                    DrgCheckStatus.Fail,
                    "The native hook reported: " + Trim(failure),
                    "Reinstall with rl drg mods apply --allow-write; if it repeats, inspect "
                    + "FSD/Binaries/Win64/mint_hook.log for the failed resolver.");
            }
            var initialized = lines.Any(line =>
                line.Contains("hook initialized", StringComparison.OrdinalIgnoreCase));
            return initialized
                ? new DrgHookLogState(DrgCheckStatus.Pass, "hook initialized")
                : new DrgHookLogState(
                    DrgCheckStatus.Warning,
                    "The log has no 'hook initialized' line yet.",
                    "Launch the game once through rl drg play and retry.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new DrgHookLogState(
                DrgCheckStatus.Warning,
                "The hook log is unreadable: " + exception.Message,
                "Check file permissions in FSD/Binaries/Win64.");
        }
    }

    /// <summary>True when the recorded outcome predates the installed proxy DLL, so it describes a
    /// previous hook and not the current one. A hook is rewritten before a fresh native attempt, so
    /// a failure older than the DLL must not block the next launch.</summary>
    public static bool IsStale(string? logPath, string? hookPath)
    {
        if (logPath is null || hookPath is null
            || !File.Exists(logPath) || !File.Exists(hookPath))
        {
            return false;
        }
        try
        {
            return File.GetLastWriteTimeUtc(logPath) <= File.GetLastWriteTimeUtc(hookPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Trim(string value) =>
        value.Length <= 160 ? value : value[..157] + "…";
}
