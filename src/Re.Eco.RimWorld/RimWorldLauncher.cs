using System.Diagnostics;
using System.Text;
using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>One launch target: a native executable plus any fixed arguments used to reach it.</summary>
public sealed record RimWorldExecutable(string Program, IReadOnlyList<string> Arguments);

/// <summary>Launches RimWorld directly from its install directory. Steam is only a fallback when the
/// install itself came from Steam and no native executable is present.</summary>
public sealed class RimWorldLauncher(
    string? gameDir,
    bool fromSteam,
    SteamClient? steam = null,
    Func<bool>? isGameRunning = null,
    Func<RimWorldExecutable, IReadOnlyList<string>, bool>? startProcess = null,
    RimWorldPlatform? platform = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning ?? RimWorldProcess.IsRunning;
    private readonly Func<RimWorldExecutable, IReadOnlyList<string>, bool> _start =
        startProcess ?? StartProcess;
    private readonly RuntimePlatform _platform =
        RuntimePlatformExtensions.From(platform ?? RimWorldDiscovery.CurrentPlatform());

    /// <summary>Resolves the native executable for this install, or null when none exists.</summary>
    public RimWorldExecutable? FindExecutable() =>
        string.IsNullOrWhiteSpace(gameDir) ? null : FindExecutable(gameDir, _platform);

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

    /// <summary>Builds the launch preview or starts the game. A launch is refused while another
    /// RimWorld process is already running.</summary>
    public async Task<RimWorldPlayResult> PlayAsync(
        bool allowLaunch,
        string? arguments,
        CancellationToken ct)
    {
        var args = ParseArguments(arguments);
        var executable = FindExecutable();
        if (!allowLaunch)
        {
            return new RimWorldPlayResult(
                "play",
                Preview: true,
                Launched: false,
                executable?.Program,
                executable is null ? args : [.. executable.Arguments, .. args],
                executable is null && fromSteam ? "Steam app 294100" : null,
                executable is null && !fromSteam
                    ? $"No RimWorld executable was found under {gameDir ?? "<no game directory>"}."
                    : null);
        }

        if (_isGameRunning())
        {
            return new RimWorldPlayResult(
                "play",
                Preview: false,
                Launched: false,
                executable?.Program,
                args,
                null,
                "RimWorld is already running. Close it before launching another session.");
        }

        if (executable is not null)
        {
            var started = _start(executable, args);
            return new RimWorldPlayResult(
                "play",
                Preview: false,
                started,
                executable.Program,
                [.. executable.Arguments, .. args],
                null,
                started ? null : $"The launch process for {executable.Program} did not start.");
        }

        if (fromSteam && steam is not null)
        {
            var result = await steam.LaunchAsync(RimWorldDiscovery.SteamAppId, args, ct)
                .ConfigureAwait(false);
            var accepted = result.Started && result.ExitCode is 0;
            return new RimWorldPlayResult(
                "play",
                Preview: false,
                accepted,
                "steam",
                args,
                "Steam app 294100",
                accepted
                    ? null
                    : string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error)
            {
                Next = "rl rimworld status",
            };
        }

        return new RimWorldPlayResult(
            "play",
            Preview: false,
            Launched: false,
            null,
            args,
            null,
            "No RimWorld executable was found. Set the install directory with: "
            + "rl rimworld setup --game-dir <path>");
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

    private static bool StartProcess(RimWorldExecutable executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(executable.Program)
        {
            UseShellExecute = false,
        };
        foreach (var argument in executable.Arguments.Concat(arguments))
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info);
        return process is not null;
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
