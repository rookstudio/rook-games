using System.Runtime.InteropServices;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>Downloads and applies the public Butler tool used by Hytale's PWR packages. Butler is
/// only fetched for a PWR mirror install; ZIP packages and the official downloader never need it.</summary>
internal sealed class HytaleButler(HttpClient http, string root)
{
    private static readonly TimeSpan ApplyTimeout = TimeSpan.FromMinutes(15);
    private readonly string _root = Path.GetFullPath(root);

    public async Task<string> EnsureAsync(
        IProgress<HytaleInstallProgress>? progress,
        CancellationToken ct)
    {
        var directory = Path.Combine(_root, "butler");
        var executable = Path.Combine(
            directory,
            OperatingSystem.IsWindows() ? "butler.exe" : "butler");
        if (File.Exists(executable))
        {
            if (await WorksAsync(executable, ct).ConfigureAwait(false))
                return executable;
            TryDelete(executable);
        }

        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, "butler.zip");
        var os = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "darwin"
                : "linux";
        var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? "arm64"
            : "amd64";
        var url = $"https://broth.itch.zone/butler/{os}-{arch}/LATEST/archive/default";
        progress?.Report(new HytaleInstallProgress("butler", 0, 0));
        using (var response = await http.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            ct).ConfigureAwait(false))
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new HytaleInstallException(
                    $"Could not download Butler: HTTP {(int)response.StatusCode}.");
            }
            await using var input = await response.Content.ReadAsStreamAsync(ct)
                .ConfigureAwait(false);
            await using var output = new FileStream(
                archive,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                128 * 1024,
                useAsync: true);
            await input.CopyToAsync(output, ct).ConfigureAwait(false);
        }

        try
        {
            Archives.Extract(
                archive,
                directory,
                new ArchiveLimits { MaxEntries = 512, MaxEntryBytes = 256L * 1024 * 1024 });
        }
        catch (Exception exception) when (exception is PathSafetyException or ArchiveLimitException)
        {
            throw new HytaleInstallException(
                $"The Butler archive is invalid: {exception.Message}", exception);
        }
        finally
        {
            TryDelete(archive);
        }

        if (!File.Exists(executable))
            throw new HytaleInstallException("The Butler archive did not contain its executable.");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                executable,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        return executable;
    }

    public async Task ApplyAsync(
        string pwr,
        string target,
        CancellationToken ct)
    {
        var executable = await EnsureAsync(progress: null, ct).ConfigureAwait(false);
        Directory.CreateDirectory(target);
        var staging = Path.Combine(target, ".butler-staging");
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);
        try
        {
            var result = await new ToolRunner().RunAsync(
                new ToolRequest(
                    executable,
                    ["apply", "--staging-dir", staging, pwr, target],
                    WorkingDirectory: target,
                    Timeout: ApplyTimeout,
                    KillTree: true),
                ct).ConfigureAwait(false);
            if (result.TimedOut)
                throw new HytaleInstallException("Butler timed out while applying the PWR package.");
            if (result.ExitCode != 0)
            {
                throw new HytaleInstallException(
                    $"Butler could not apply the PWR package (exit {result.ExitCode}): "
                    + Tail(result.StandardError));
            }
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    private static async Task<bool> WorksAsync(string executable, CancellationToken ct)
    {
        try
        {
            var result = await new ToolRunner().RunAsync(
                new ToolRequest(
                    executable,
                    ["version"],
                    Timeout: TimeSpan.FromSeconds(10),
                    KillTree: true),
                ct).ConfigureAwait(false);
            return !result.TimedOut && result.ExitCode == 0;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Tail(string value)
    {
        var clean = value.Trim();
        return clean.Length <= 2_000 ? clean : clean[^2_000..];
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
