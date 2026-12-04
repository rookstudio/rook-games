using System.Globalization;
using Re.Steam;

namespace Re.Eco.Valheim;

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

/// <summary>Hands a Steam-owned launch to the client. This is the one external handoff: Steam owns
/// the process and this launcher cannot observe its exit. Every direct start goes through the
/// ecosystem's <see cref="ValheimLaunch"/> and the shared launch workflow instead.</summary>
public sealed class ValheimSteamHandoff(
    ValheimGame game,
    SteamClient? steam,
    Func<bool>? isGameRunning = null)
{
    private readonly ValheimGame _game = game ?? throw new ArgumentNullException(nameof(game));
    private readonly Func<bool> _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;

    /// <summary>Builds and optionally asks Steam to start the game.</summary>
    public async Task<ValheimLaunchResult> LaunchAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var status = await _game.StatusAsync(ct).ConfigureAwait(false);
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
        var client = steam;
        if (client is null)
        {
            return Refused(
                "The Steam client was not found. Start Steam install discovery with "
                + "RL_STEAM_ROOT, or launch directly without --via-steam.",
                status.Loader);
        }
        var spec = client.LaunchSpec(ValheimSteam.AppId, arguments);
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
                status.Loader.Installed
                    ? "Steam applies your configured launch options; this launcher never edits "
                        + "them."
                    : "The BepInEx loader is not installed; mods will not load. Run: "
                        + "rl valheim loader install --allow-network --allow-write. Steam "
                        + "applies your configured launch options and this launcher never edits "
                        + "them.",
                status.Loader);
        }
        var result = await client.LaunchAsync(ValheimSteam.AppId, arguments, ct)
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
