using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;
using Re.Platform;

namespace Re.Eco.HoYo;

/// <summary>The declared launchable names the HoYo family uses for host-owned external handoff.
/// Every name must match a <c>launchables</c> entry in each module's <c>sandbox.grants.json</c>.</summary>
public static class HoYoExternalLaunchables
{
    /// <summary>The declared <c>steam://</c> external-URI launchable used by Steam hand-offs.</summary>
    public const string SteamUri = "steam-uri";
}

/// <summary>One external start a HoYo command asks the host to perform. It is deliberately a value,
/// so tests can observe the exact command without starting anything.</summary>
public sealed record HoYoProcessRequest(
    string FileName,
    string? Arguments = null,
    string? WorkingDirectory = null,
    bool ShellExecute = false,
    string? HandoffName = null);

/// <summary>The bounded outcome of an external start.</summary>
public sealed record HoYoProcessStart(bool Started, string? Error);

/// <summary>The machine facts discovery and launch need. A test substitutes this interface with a
/// temporary tree; production reads the real environment and, on Windows only, the registry.</summary>
public interface IHoYoPlatform
{
    /// <summary>True on Windows, the only host that can run the native client.</summary>
    bool IsWindows { get; }

    /// <summary>The program-files folder, or null when the host has none.</summary>
    string? ProgramFiles { get; }

    /// <summary>The 32-bit program-files folder, or null when the host has none.</summary>
    string? ProgramFilesX86 { get; }

    /// <summary>The per-user local application data folder, or null when unknown.</summary>
    string? LocalAppData { get; }

    /// <summary>The current user's profile folder (<c>%USERPROFILE%</c>), or null when unknown. It
    /// is the anchor for the LocalLow and Temp folders HYP publishes.</summary>
    string? UserProfile { get; }

    /// <summary>Reads one process environment variable.</summary>
    string? GetEnvironmentVariable(string name);

    /// <summary>Whether a machine registry key exists; always false off Windows.</summary>
    bool MachineRegistryKeyExists(string keyPath);

    /// <summary>Reads one string value from the machine registry; null when absent or unreadable.</summary>
    string? ReadMachineRegistryString(string keyPath, string valueName);

    /// <summary>Starts one process or shell URL and never throws for a missing program.</summary>
    HoYoProcessStart Start(HoYoProcessRequest request);
}

/// <summary>The production host. Registry access is guarded by an OS check so the same assembly
/// loads on Linux, where discovery simply finds no Steam registry entry.</summary>
public sealed class HoYoSystemPlatform : IHoYoPlatform
{
    private readonly IPlatformEnvironment _environment;
    private readonly IProcessSessions? _processSessions;
    private readonly IExternalHandoff? _externalHandoff;

    /// <summary>Creates the host adapter. When <paramref name="processSessions"/> is supplied,
    /// non-shell starts go through that host-owned seam; when <paramref name="externalHandoff"/>
    /// is supplied, shell/URI starts go through that host-owned seam instead of calling
    /// <see cref="Process.Start(ProcessStartInfo)"/> directly. A guest supplies both seams, so it
    /// never starts an OS process or shell handler itself.</summary>
    public HoYoSystemPlatform(
        IPlatformEnvironment environment,
        IProcessSessions? processSessions = null,
        IExternalHandoff? externalHandoff = null)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _processSessions = processSessions;
        _externalHandoff = externalHandoff;
    }

    /// <inheritdoc />
    public bool IsWindows => _environment.IsWindows;

    /// <inheritdoc />
    public string? ProgramFiles => Folder(Environment.SpecialFolder.ProgramFiles);

    /// <inheritdoc />
    public string? ProgramFilesX86 => Folder(Environment.SpecialFolder.ProgramFilesX86);

    /// <inheritdoc />
    public string? LocalAppData => Folder(Environment.SpecialFolder.LocalApplicationData);

    /// <inheritdoc />
    public string? UserProfile => Folder(Environment.SpecialFolder.UserProfile);

    /// <inheritdoc />
    public string? GetEnvironmentVariable(string name) =>
        _environment.GetEnvironmentVariable(name);

    /// <inheritdoc />
    public bool MachineRegistryKeyExists(string keyPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(keyPath))
            return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath);
            return key is not null;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException or IOException
                or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public string? ReadMachineRegistryString(string keyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(keyPath))
            return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException or IOException
                or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public HoYoProcessStart Start(HoYoProcessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ShellExecute)
        {
            if (_externalHandoff is not null)
                return StartThroughHandoff(request);
            if (_processSessions is not null)
            {
                return new HoYoProcessStart(
                    false,
                    $"The host did not provide an external handoff seam for '{request.FileName}'.");
            }

            return StartDirect(request);
        }

        if (_processSessions is not null)
            return StartThroughProcessSessions(request);
        if (_externalHandoff is not null)
        {
            return new HoYoProcessStart(
                false,
                $"The host did not provide a process session seam for '{request.FileName}'.");
        }

        return StartDirect(request);
    }

    private HoYoProcessStart StartThroughHandoff(HoYoProcessRequest request)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(request.Arguments))
            {
                return new HoYoProcessStart(
                    false,
                    $"The host external handoff seam does not accept arguments for '{request.FileName}'.");
            }

            string? scheme = null;
            if (Uri.TryCreate(request.FileName, UriKind.Absolute, out var uri)
                && !string.IsNullOrWhiteSpace(uri.Scheme))
            {
                scheme = uri.Scheme.ToLowerInvariant();
            }

            var handoffRequest = new ExternalHandoffRequest(
                request.FileName,
                Scheme: scheme,
                Name: request.HandoffName);
            var handoffTask = Task.Run(async () =>
                await _externalHandoff!
                    .HandoffAsync(handoffRequest, CancellationToken.None)
                    .ConfigureAwait(false));
            if (!handoffTask.Wait(TimeSpan.FromSeconds(15)))
            {
                return new HoYoProcessStart(
                    false,
                    $"'{request.FileName}' did not hand off within the host deadline.");
            }

            var result = handoffTask.Result;
            if (result is null)
            {
                return new HoYoProcessStart(
                    false, $"The host did not hand off '{request.FileName}'.");
            }

            if (result.Started)
                return new HoYoProcessStart(true, null);
            var error = !string.IsNullOrWhiteSpace(result.Error)
                ? result.Error
                : !string.IsNullOrWhiteSpace(result.ErrorCode)
                    ? result.ErrorCode
                    : $"The host did not hand off '{request.FileName}'.";
            return new HoYoProcessStart(false, error);
        }
        catch (AggregateException exception)
        {
            var message = exception.InnerException?.Message ?? exception.Message;
            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' could not be handed off: {message}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' could not be handed off: {exception.Message}");
        }
    }

    private static HoYoProcessStart StartDirect(HoYoProcessRequest request)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = request.FileName,
                UseShellExecute = request.ShellExecute,
            };
            if (request.Arguments is { Length: > 0 })
                info.Arguments = request.Arguments;
            if (request.WorkingDirectory is { Length: > 0 })
                info.WorkingDirectory = request.WorkingDirectory;
            using var process = Process.Start(info);
            return process is null
                ? new HoYoProcessStart(false, $"The host did not start '{request.FileName}'.")
                : new HoYoProcessStart(true, null);
        }
        catch (Exception exception) when (
            exception is Win32Exception or InvalidOperationException
                or PlatformNotSupportedException or IOException)
        {
            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' could not be started: {exception.Message}");
        }
    }

    private HoYoProcessStart StartThroughProcessSessions(HoYoProcessRequest request)
    {
        try
        {
            var workingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
                ? Path.GetDirectoryName(Path.GetFullPath(request.FileName)) ?? string.Empty
                : request.WorkingDirectory;
            var spec = new ProcessSessionSpec(
                request.FileName,
                SplitArguments(request.Arguments),
                workingDirectory,
                new Dictionary<string, string>(StringComparer.Ordinal));
            var sessionTask = Task.Run(async () =>
                await _processSessions!
                    .StartAsync(spec, CancellationToken.None)
                    .ConfigureAwait(false));
            if (sessionTask.Wait(TimeSpan.FromSeconds(15)))
            {
                _ = sessionTask.Result;
                return new HoYoProcessStart(true, null);
            }

            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' did not start within the host launch deadline.");
        }
        catch (AggregateException exception)
        {
            var message = exception.InnerException?.Message ?? exception.Message;
            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' could not be started: {message}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new HoYoProcessStart(
                false,
                $"'{request.FileName}' could not be started: {exception.Message}");
        }
    }

    private static IReadOnlyList<string> SplitArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return [];
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var character in arguments)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(character) && !quoted)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(character);
        }

        if (current.Length > 0)
            result.Add(current.ToString());
        return result;
    }

    private string? Folder(Environment.SpecialFolder folder)
    {
        var path = _environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(path)
            || path.Contains('\0', StringComparison.Ordinal)
            || !Path.IsPathFullyQualified(path))
        {
            return null;
        }

        var segments = path.Split(['/', '\\'], StringSplitOptions.None);
        if (segments.Any(segment => segment is "." or ".."))
            return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException
                or System.Security.SecurityException)
        {
            return null;
        }
    }
}
