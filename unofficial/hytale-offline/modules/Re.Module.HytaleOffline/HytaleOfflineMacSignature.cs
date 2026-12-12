namespace Re.Module.HytaleOffline;

/// <summary>Re-applies the ad-hoc macOS code signature after the client executable is rewritten.
/// Modifying a Mach-O binary invalidates its signature; a bundle must be signed as a bundle, not
/// as its inner executable. The operation is a no-op on other platforms.</summary>
internal static class HytaleOfflineMacSignature
{
    public static string Target(string clientPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientPath);
        var directory = Directory.Exists(clientPath)
            ? new DirectoryInfo(clientPath)
            : new FileInfo(clientPath).Directory;
        while (directory is not null)
        {
            if (directory.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                return directory.FullName;
            directory = directory.Parent;
        }

        return Path.GetFullPath(clientPath);
    }

    public static async Task SignAsync(
        string clientPath,
        Func<string, IReadOnlyList<string>, CancellationToken,
            Task<HytaleOfflineProcessResult>>? run = null,
        bool? isMacOs = null,
        CancellationToken ct = default)
    {
        if (!(isMacOs ?? OperatingSystem.IsMacOS()))
            return;
        var target = Target(clientPath);
        var result = await (run ?? HytaleOfflineProcessRunner.RunAsync)(
            "codesign",
            ["--force", "--sign", "-", target],
            ct).ConfigureAwait(false);
        if (result.ExitCode == 0)
            return;
        var output = result.Output.Trim();
        if (output.Length > 400)
            output = output[..400] + "...";
        throw new HytaleOfflineException(
            $"codesign exited {result.ExitCode} while signing '{target}'."
            + (output.Length == 0 ? string.Empty : $" {output}"));
    }
}
