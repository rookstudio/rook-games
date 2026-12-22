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
public sealed class RimWorldLaunch(RimWorldWorkspace workspace) : ILaunchable
{
    private readonly RimWorldWorkspace _workspace =
        workspace ?? throw new ArgumentNullException(nameof(workspace));

    /// <inheritdoc />
    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(subject.Kind, RimWorldSubject.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a RimWorld install.", nameof(subject));
        ct.ThrowIfCancellationRequested();

        var install = _workspace.RequireInstall();
        var platform = RuntimePlatformExtensions.From(_workspace.Platform);
        var executable = FindExecutable(install, platform)
            ?? throw new InvalidOperationException(
                "No RimWorld executable was found. Set the install directory with: "
                + "rl rimworld setup --game-dir <path>");
        var extra = request.Arguments ?? [];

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
        ArgumentNullException.ThrowIfNull(request);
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

        var install = _workspace.RequireInstall();
        var executable = FindExecutable(
            install, RuntimePlatformExtensions.From(_workspace.Platform));
        List<string>? expectedArguments = null;
        if (executable is not null)
        {
            expectedArguments = [.. executable.Arguments, .. (request.Arguments ?? [])];
        }
        if (executable is null
            || !string.Equals(approved.Executable, executable.Program, StringComparison.Ordinal)
            || expectedArguments is null
            || !approved.Arguments.SequenceEqual(expectedArguments, StringComparer.Ordinal))
        {
            return Task.FromResult(new ProcessOutcome(
                Started: false,
                Successful: false,
                ExitCode: null,
                StandardOutput: null,
                StandardError: null,
                Error: "The approved launch description does not match RimWorld's current "
                    + "executable and requested arguments.",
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

    /// <summary>Resolves a platform's native game entrypoint. Windows prefers
    /// <c>RimWorld.exe</c>, Linux prefers the 1.7 <c>RimWorld</c> binary, and macOS resolves a
    /// bundle and its <c>Contents/MacOS</c> binary.</summary>
    public static RimWorldExecutable? FindExecutable(string gameDir, RuntimePlatform platform)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);
        if (platform == RuntimePlatform.MacOS)
            return FindMacExecutable(gameDir);
        var names = platform == RuntimePlatform.Windows
            ? new[] { "RimWorld.exe", "RimWorldWin64.exe", "RimWorldWin.exe" }
            : new[] { "RimWorld", "RimWorldLinux", "RimWorld.x86_64", "RimWorldLinux.x86_64" };
        foreach (var name in names)
        {
            var path = Path.Combine(gameDir, name);
            if (File.Exists(path))
                return new RimWorldExecutable(path, []);
        }
        return null;
    }

    /// <summary>Resolves the entrypoint for a discovery result, using the bundle and content
    /// directories it already found and this process's platform.</summary>
    public static RimWorldExecutable? FindExecutable(RimWorldInstall install) =>
        FindExecutable(
            install,
            RuntimePlatformExtensions.From(RimWorldDiscovery.CurrentPlatform()));

    /// <summary>Resolves the entrypoint for a discovery result on an explicit platform. A macOS
    /// bundle recorded by discovery is preferred over its content directory, then the game
    /// directory is examined normally.</summary>
    public static RimWorldExecutable? FindExecutable(
        RimWorldInstall install,
        RuntimePlatform platform)
    {
        ArgumentNullException.ThrowIfNull(install);
        if (platform == RuntimePlatform.MacOS)
        {
            if (!string.IsNullOrWhiteSpace(install.BundleDir))
            {
                var fromBundle = FromBundle(install.BundleDir);
                if (fromBundle is not null)
                    return fromBundle;
            }
        }
        if (!string.IsNullOrWhiteSpace(install.ContentDir))
        {
            var fromContent = FindExecutable(install.ContentDir, platform);
            if (fromContent is not null)
                return fromContent;
        }
        return string.IsNullOrWhiteSpace(install.GameDir)
            ? null
            : FindExecutable(install.GameDir, platform);
    }

    private static RimWorldExecutable? FindMacExecutable(string gameDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);
        var bundles = new List<string>();
        var enclosing = RimWorldDiscovery.FindBundleDir(gameDir);
        if (enclosing is not null)
            bundles.Add(enclosing);
        if (EndsWithApp(gameDir))
        {
            bundles.Add(gameDir);
        }
        else
        {
            bundles.Add(Path.Combine(gameDir, "RimWorld.app"));
            bundles.Add(Path.Combine(gameDir, "RimWorldMac.app"));
        }
        var content = RimWorldDiscovery.ResolveContentDir(gameDir);
        if (content is not null)
        {
            bundles.Add(Path.Combine(content, "RimWorld.app"));
            bundles.Add(Path.Combine(content, "RimWorldMac.app"));
            var parent = Path.GetDirectoryName(content);
            if (!string.IsNullOrEmpty(parent))
            {
                bundles.Add(Path.Combine(parent, "RimWorld.app"));
                bundles.Add(Path.Combine(parent, "RimWorldMac.app"));
            }
        }
        var distinct = bundles.Distinct(StringComparer.Ordinal).ToList();
        foreach (var bundle in distinct)
        {
            if (!Directory.Exists(bundle))
                continue;
            foreach (var name in new[] { "RimWorld", "RimWorldMac" })
            {
                var binary = Path.Combine(bundle, "Contents", "MacOS", name);
                if (File.Exists(binary))
                    return new RimWorldExecutable(binary, []);
            }
        }
        foreach (var bundle in distinct)
        {
            if (Directory.Exists(bundle))
                return new RimWorldExecutable("open", ["-a", bundle]);
        }
        return null;
    }

    private static RimWorldExecutable? FromBundle(string bundle)
    {
        if (string.IsNullOrWhiteSpace(bundle) || !Directory.Exists(bundle))
            return null;
        foreach (var name in new[] { "RimWorld", "RimWorldMac" })
        {
            var binary = Path.Combine(bundle, "Contents", "MacOS", name);
            if (File.Exists(binary))
                return new RimWorldExecutable(binary, []);
        }
        return new RimWorldExecutable("open", ["-a", bundle]);
    }

    private static bool EndsWithApp(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .EndsWith(".app", StringComparison.OrdinalIgnoreCase);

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
