using System.Diagnostics;

namespace Re.Module.HytaleOffline;

/// <summary>The exit code and combined output of one local platform command.</summary>
internal sealed record HytaleOfflineProcessResult(int ExitCode, string Output);

/// <summary>Runs a platform tool with argument-safe redirection. No shell, no inherited output and
/// no secret in the argument list beyond what the caller explicitly passes.</summary>
internal static class HytaleOfflineProcessRunner
{
    public static async Task<HytaleOfflineProcessResult> RunAsync(
        string file,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        if (!process.Start())
            throw new InvalidOperationException($"Could not start '{file}'.");
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var output = (await stdout.ConfigureAwait(false)) + "\n"
            + (await stderr.ConfigureAwait(false));
        return new HytaleOfflineProcessResult(process.ExitCode, output.Trim());
    }
}
