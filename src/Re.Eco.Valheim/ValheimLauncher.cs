using System.Diagnostics;
using System.Globalization;
using Re.Steam;

namespace Re.Eco.Valheim;

/// <summary>Starts one prepared process and returns its id. Injected so launch planning is tested
/// without starting a game.</summary>
public interface IValheimProcessStarter
{
    /// <summary>Starts the process described by <paramref name="start"/>.</summary>
    string Start(ProcessStartInfo start);
}

/// <summary>The production process starter.</summary>
public sealed class ValheimProcessStarter : IValheimProcessStarter
{
    /// <inheritdoc />
    public string Start(ProcessStartInfo start)
    {
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("The Valheim process could not be started.");
        return process.Id.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>The direct launch plan or its preview. Steam launches are deliberately separate: they
/// use the client's app launch and never rewrite Steam launch options.</summary>
public sealed record ValheimLaunchResult(
    bool Accepted,
    bool Preview,
    string Mode,
    string Action,
    string? Command,
    string? Error,
    string? Next,
    string? ProcessId,
    IReadOnlyDictionary<string, string> Environment,
    string? Warning,
    ValheimLoaderState Loader);

/// <summary>Plans and starts Valheim directly or through Steam. Direct starts use the BepInEx start
/// script and set the Steam app environment variables Steam authentication needs.</summary>
public sealed class ValheimLauncher(
    ValheimGame game,
    SteamClient? steam,
    IValheimProcessStarter? processStarter = null,
    Func<bool>? isGameRunning = null)
{
    private readonly IValheimProcessStarter _processStarter =
        processStarter ?? new ValheimProcessStarter();
    private readonly Func<bool> _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;

    /// <summary>Builds and optionally starts a launch.</summary>
    public async Task<ValheimLaunchResult> LaunchAsync(
        bool allowLaunch,
        bool viaSteam,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (_isGameRunning())
        {
            return Refused(
                "Valheim is already running. Close it before starting another session.",
                status.Loader);
        }
        if (!status.App.Installed)
        {
            return Refused(
                "Valheim is not installed. Install it through Steam, then run: rl valheim status",
                status.Loader);
        }
        return viaSteam
            ? await LaunchViaSteamAsync(allowLaunch, arguments, status.Loader, ct)
                .ConfigureAwait(false)
            : LaunchDirect(allowLaunch, arguments, status);
    }

    private async Task<ValheimLaunchResult> LaunchViaSteamAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        ValheimLoaderState loader,
        CancellationToken ct)
    {
        if (steam is null)
        {
            return Refused(
                "The Steam client was not found. Start Steam install discovery with "
                + "RL_STEAM_ROOT, or launch directly without --via-steam.",
                loader);
        }
        var spec = steam.LaunchSpec(ValheimSteam.AppId, arguments);
        var command = Display(spec.Program, spec.Arguments);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SteamAppId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
            ["SteamGameId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
        };
        if (!allowLaunch)
        {
            return new ValheimLaunchResult(
                false,
                true,
                "steam",
                "preview",
                command,
                null,
                "rl valheim play --via-steam --allow-launch",
                null,
                environment,
                loader.Installed
                    ? "Steam applies your configured launch options; this launcher never edits "
                        + "them."
                    : "The BepInEx loader is not installed; mods will not load. Run: "
                        + "rl valheim loader install --allow-network --allow-write. Steam "
                        + "applies your configured launch options and this launcher never edits "
                        + "them.",
                loader);
        }
        var result = await steam.LaunchAsync(ValheimSteam.AppId, arguments, ct)
            .ConfigureAwait(false);
        return new ValheimLaunchResult(
            result.Started,
            false,
            "steam",
            result.Started ? "external-handoff" : "refused",
            command,
            result.Started
                ? null
                : string.IsNullOrWhiteSpace(result.Error)
                    ? "Steam did not accept the launch."
                    : result.Error,
            "rl valheim status",
            null,
            environment,
            result.Started
                ? "Steam owns the game process; BepInEx loads only when your Steam launch "
                    + "options run the BepInEx start script."
                : null,
            loader);
    }

    private ValheimLaunchResult LaunchDirect(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        ValheimStatus status)
    {
        if (status.App is not { Installed: true, Executable: { } executable }
            || status.App.InstallDirectory is not { } gameDirectory)
        {
            return Refused(
                "Valheim's executable was not found; Steam may still be downloading the game.",
                status.Loader);
        }
        var useScript = status.Loader.Installed
            && !OperatingSystem.IsWindows()
            && game.Layout.StartScriptPath is { } script
            && File.Exists(script);
        var start = new ProcessStartInfo
        {
            FileName = useScript ? game.Layout.StartScriptPath! : executable,
            WorkingDirectory = gameDirectory,
            UseShellExecute = false,
        };
        start.Environment["SteamAppId"] =
            ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture);
        start.Environment["SteamGameId"] =
            ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture);
        if (useScript)
            start.ArgumentList.Add(gameDirectory);
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SteamAppId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
            ["SteamGameId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
        };
        var command = Display(
            start.FileName,
            start.ArgumentList.Count == 0 ? [] : start.ArgumentList.ToArray());
        var warning = status.Loader.Installed
            ? null
            : "The BepInEx loader is not installed; mods will not load. Run: "
                + "rl valheim loader install --allow-network --allow-write";
        if (!allowLaunch)
        {
            return new ValheimLaunchResult(
                false,
                true,
                useScript ? "direct-bepinex" : "direct-vanilla",
                "preview",
                command,
                null,
                "rl valheim play --allow-launch",
                null,
                environment,
                warning,
                status.Loader);
        }
        var processId = _processStarter.Start(start);
        return new ValheimLaunchResult(
            true,
            false,
            useScript ? "direct-bepinex" : "direct-vanilla",
            "managed-start",
            command,
            null,
            "rl valheim status",
            processId,
            environment,
            warning,
            status.Loader);
    }

    private static ValheimLaunchResult Refused(
        string error,
        ValheimLoaderState loader) =>
        new(
            false,
            false,
            "none",
            "refused",
            null,
            error,
            "rl valheim status",
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            null,
            loader);

    private static string Display(string program, IReadOnlyList<string> arguments) =>
        string.Join(' ', new[] { Quote(program) }.Concat(arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}
