using System.Text;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>One launch target: a native executable plus any fixed arguments used to reach it.</summary>
public sealed record RimWorldExecutable(string Program, IReadOnlyList<string> Arguments);

/// <summary>Describes and starts RimWorld's native process through the platform's shared launch
/// workflow. The executable and its fixed arguments are what discovery already resolved; the only
/// additions are the arguments a person typed after <c>--args</c>. Nothing is written here: the
/// description names a target, and the bound process boundary decides whether it may run.
///
/// <para>RimWorld is launched as a detached child with the game directory as its working area and no
/// environment changes; the game is expected to outlive the launcher.</para></summary>
public sealed class RimWorldLaunch : ILaunchable
{
    private readonly RimWorldWorkspace _workspace;
    private readonly object _gate = new();
    private IReadOnlyList<string> _arguments;

    /// <summary>Creates the launch over the workspace discovery reads.</summary>
    public RimWorldLaunch(RimWorldWorkspace workspace, IReadOnlyList<string>? extraArguments = null)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _arguments = extraArguments?.ToArray() ?? [];
    }

    /// <summary>Sets the extra game arguments for the next launch. The product command supplies the
    /// person's <c>--args</c> here; the shared launch surface itself carries no free-form argument
    /// list. The description the workflow approves is the one this instance produces.</summary>
    public void SetArguments(IReadOnlyList<string>? arguments)
    {
        lock (_gate)
            _arguments = arguments?.ToArray() ?? [];
    }

    /// <summary>Forgets any extra arguments a preview left behind.</summary>
    public void ClearArguments()
    {
        lock (_gate)
            _arguments = [];
    }

    /// <inheritdoc />
    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, RimWorldSubject.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a RimWorld install.", nameof(subject));
        ct.ThrowIfCancellationRequested();

        var install = _workspace.RequireInstall();
        var executable = FindExecutable(
                install.GameDir!, RuntimePlatformExtensions.From(_workspace.Platform))
            ?? throw new InvalidOperationException(
                "No RimWorld executable was found. Set the install directory with: "
                + "rl rimworld setup --game-dir <path>");
        IReadOnlyList<string> extra;
        lock (_gate)
            extra = _arguments;

        // The game directory is where the child starts; the module's storage declaration grants that
        // read for the one process the shared workflow starts. No placeholder areas are used because
        // this is a native executable, not a JVM launch.
        return Task.FromResult(new LaunchDescription(
            executable.Program,
            [.. executable.Arguments, .. extra],
            install.GameDir!,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Detached,
            Caveat: null,
            Play: new PlayDescriptor(
                "eco:rimworld",
                "RimWorld",
                subject.Id,
                subject.Id,
                request.Identity?.Id,
                Tracking: PlayTracking.Detached)));
    }

    /// <inheritdoc />
    public Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);
        // The preview stays available while the game runs, but an approved launch refuses: RimWorld
        // rewrites ModsConfig.xml on exit and a second session would race the first.
        if (_workspace.IsGameRunning)
        {
            return Task.FromResult(new ProcessOutcome(
                Started: false,
                Successful: false,
                ExitCode: null,
                StandardOutput: null,
                StandardError: null,
                Error: "RimWorld is already running. Close it before launching another session.",
                TimeSpan.Zero));
        }
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            approved.Environment,
            approved.Secrets,
            WaitForExit: false,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Detached);
        return starter.StartAsync(spec, ct);
    }

    /// <summary>Resolves a platform's native game entrypoint.</summary>
    public static RimWorldExecutable? FindExecutable(string gameDir, RuntimePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);
        if (platform == RuntimePlatform.MacOS)
        {
            var bundle = Path.Combine(gameDir, "RimWorld.app");
            var binary = Path.Combine(bundle, "Contents", "MacOS", "RimWorld");
            if (File.Exists(binary))
                return new RimWorldExecutable(binary, []);
            if (Directory.Exists(bundle))
                return new RimWorldExecutable("open", ["-a", bundle]);
            return null;
        }
        var names = platform == RuntimePlatform.Windows
            ? new[] { "RimWorldWin64.exe", "RimWorldWin.exe" }
            : new[] { "RimWorldLinux" };
        foreach (var name in names)
        {
            var path = Path.Combine(gameDir, name);
            if (File.Exists(path))
                return new RimWorldExecutable(path, []);
        }
        return null;
    }

    /// <summary>Splits a command-line tail into arguments, honouring double quotes.</summary>
    public static IReadOnlyList<string> ParseArguments(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var arguments = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var character in text)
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
                    arguments.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }
            current.Append(character);
        }
        if (current.Length > 0)
            arguments.Add(current.ToString());
        return arguments;
    }
}

/// <summary>The platform a launch executes on.</summary>
public enum RuntimePlatform
{
    /// <summary>Linux, including Steam Runtime wrappers.</summary>
    Linux,

    /// <summary>Windows.</summary>
    Windows,

    /// <summary>macOS application bundle.</summary>
    MacOS,
}

internal static class RuntimePlatformExtensions
{
    internal static RuntimePlatform From(RimWorldPlatform platform) => platform switch
    {
        RimWorldPlatform.Windows => RuntimePlatform.Windows,
        RimWorldPlatform.MacOS => RuntimePlatform.MacOS,
        _ => RuntimePlatform.Linux,
    };
}
