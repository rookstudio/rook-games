using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Hytale;

/// <summary>Starts the stock Hytale client in its own offline mode. The launcher never patches
/// the client binary, installs a local authentication server or reads Hytale's account store: the
/// client receives the documented `--auth-mode offline` identity arguments and the platform
/// supervises the process to exit.</summary>
public sealed class HytaleLaunch : ILaunchable
{
    /// <summary>What offline Play promises and what it does not.</summary>
    public const string OfflineCaveat =
        "Offline Play starts the stock Hytale client with a local name and UUID. Single-player "
        + "and LAN play work; official servers and account-bound services reject an offline "
        + "identity. The launcher does not patch the client or run an authentication server.";

    private readonly HytaleGame _game;
    private readonly Func<bool> _isRunning;
    private readonly object _gate = new();
    private IReadOnlyList<string> _arguments = [];
    private string? _java;

    /// <summary>Creates the launch over local state and discovery.</summary>
    public HytaleLaunch(HytaleGame game, Func<bool>? isRunning = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _isRunning = isRunning ?? HytaleProcess.IsRunning;
    }

    /// <summary>Sets the extra client arguments and the Java override for the next launch.</summary>
    public void SetOverrides(IReadOnlyList<string>? arguments, string? javaExecutable)
    {
        lock (_gate)
        {
            _arguments = arguments?.ToArray() ?? [];
            _java = string.IsNullOrWhiteSpace(javaExecutable)
                ? null
                : Path.GetFullPath(javaExecutable.Trim());
        }
    }

    /// <summary>Forgets the last command's overrides.</summary>
    public void ClearOverrides()
    {
        lock (_gate)
        {
            _arguments = [];
            _java = null;
        }
    }

    /// <summary>Resolves the exact offline invocation without starting it. A product command uses
    /// this for a preview that shows the arguments the supervisor will receive.</summary>
    public async Task<HytaleLocalLaunch> DescribeLocalAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ResolveAsync(subject, request, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resolved = await ResolveAsync(subject, request, ct).ConfigureAwait(false);
        return new LaunchDescription(
            resolved.Executable,
            resolved.Arguments,
            resolved.WorkingArea,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            OfflineCaveat,
            Play: new PlayDescriptor(
                "eco:hytale",
                "Hytale",
                resolved.InstanceId,
                resolved.InstanceName,
                resolved.ProfileId,
                resolved.Build,
                resolved.Branch))
        {
            Environment = DescribeEnvironment(resolved.WorkingArea),
        };
    }

    /// <inheritdoc />
    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);
        var resolved = await ResolveAsync(subject, request, ct).ConfigureAwait(false);
        if (!string.Equals(approved.Executable, resolved.Executable, StringComparison.Ordinal)
            || !approved.Arguments.SequenceEqual(resolved.Arguments, StringComparer.Ordinal))
        {
            throw new HytaleException(
                "The Hytale instance or profile changed after the preview. Run Play again so the "
                + "new process is described and approved.");
        }

        var java = await _game.Java.InspectAsync(resolved.JavaExecutable, ct).ConfigureAwait(false);
        if (!java.Exists)
        {
            throw new HytaleException(
                "Hytale needs a Java 25 runtime, but the configured executable is missing. Run: "
                + "rl hytale instance java NAME --java /path/to/java25");
        }
        if (!java.Compatible)
        {
            throw new HytaleException(
                $"Hytale needs Java 25 or newer; '{resolved.JavaExecutable}' reports "
                + $"{java.Detail ?? "an unknown version"}. Run: rl hytale instance java NAME "
                + "--java /path/to/java25");
        }

        Directory.CreateDirectory(resolved.UserDataDirectory);
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            approved.Environment,
            approved.Secrets,
            WaitForExit: true,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Platform);
        return await starter.StartAsync(spec, ct).ConfigureAwait(false);
    }

    /// <summary>The non-secret environment the client needs, computed from the resolved game
    /// directory when the launch is described. <see cref="StartAsync"/> never rebuilds it: the
    /// approved description is the one source of truth.</summary>
    private static Dictionary<string, string> DescribeEnvironment(string workingArea)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!OperatingSystem.IsLinux())
            return environment;
        var clientDirectory = Path.Combine(workingArea, "Client");
        var existing = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        environment["LD_LIBRARY_PATH"] = string.IsNullOrWhiteSpace(existing)
            ? clientDirectory
            : clientDirectory + ":" + existing;
        return environment;
    }

    private async Task<HytaleLocalLaunch> ResolveAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytalePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a Hytale instance.", nameof(subject));
        if (!request.Offline)
        {
            throw new HytaleException(
                "This Hytale module launches offline only. Run: rl hytale play --allow-launch");
        }
        if (_isRunning())
        {
            throw new HytaleException(
                "Hytale is already running. Close it before starting another session.");
        }

        var instance = await _game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var profile = await _game.ResolveProfileAsync(request.Identity?.Id, ct).ConfigureAwait(false);
        var executable = HytaleLayout.ClientExecutable(instance.GameDirectory);
        if (!File.Exists(executable))
        {
            throw new HytaleException(
                $"Hytale's client was not found at '{executable}'. Run: rl hytale install "
                + "--allow-download (or install it with the official launcher), then retry.");
        }
        if (!Directory.Exists(instance.GameDirectory))
        {
            throw new HytaleException(
                $"Hytale instance '{instance.Name}' points at missing game directory "
                + $"'{instance.GameDirectory}'.");
        }

        string? java;
        IReadOnlyList<string> extra;
        lock (_gate)
        {
            java = _java;
            extra = _arguments.ToArray();
        }
        java ??= await _game.JavaForAsync(instance, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(java) || !File.Exists(java))
        {
            throw new HytaleException(
                "Hytale needs a Java 25 runtime. Install Java 25, or select one with: "
                + "rl hytale instance java NAME --java /path/to/java25");
        }

        var arguments = new List<string>(10 + extra.Count)
        {
            "--app-dir",
            instance.GameDirectory,
            "--user-dir",
            instance.UserDataDirectory,
            "--java-exec",
            java,
            "--name",
            profile.Name,
            "--auth-mode",
            "offline",
            "--uuid",
            profile.Uuid,
        };
        arguments.AddRange(extra);
        return new HytaleLocalLaunch(
            executable,
            arguments,
            instance.GameDirectory,
            instance.UserDataDirectory,
            java,
            instance.Id,
            instance.Name,
            instance.Branch,
            instance.Build,
            profile.Id);
    }
}

/// <summary>The exact offline invocation the supervisor receives: the client, its argument
/// tokens, the working directory, the user-data root and the Java 25 executable.</summary>
public sealed record HytaleLocalLaunch(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingArea,
    string UserDataDirectory,
    string JavaExecutable,
    string? InstanceId = null,
    string? InstanceName = null,
    string? Branch = null,
    string? Build = null,
    string? ProfileId = null);
