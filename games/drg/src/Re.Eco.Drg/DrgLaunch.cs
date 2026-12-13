using System.Globalization;
using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>Hands a DRG launch to Steam. The game is a Windows UE4 build; there is no native Linux
/// executable, so Proton (and Steam ownership of the process) is the only supported route. When a
/// Rook integration is installed, the launch passes <c>-disablemodding</c> so the game's built-in
/// mod manager does not fight the external pak.</summary>
public sealed class DrgLaunch(
    DrgGame game,
    SteamClient? steam,
    Func<bool>? isGameRunning = null)
{
    private readonly DrgGame _game = game ?? throw new ArgumentNullException(nameof(game));
    private readonly SteamClient? _steam = steam;
    private readonly Func<bool> _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;

    /// <summary>Builds the exact Steam request and optionally asks the client to start it. A caller
    /// that already read <paramref name="status"/> passes it in instead of paying for a second
    /// profile and pak inspection.</summary>
    public async Task<DrgLaunchResult> LaunchAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        CancellationToken ct,
        DrgStatus? status = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        status ??= await _game.StatusAsync(ct).ConfigureAwait(false);
        if (_isGameRunning())
        {
            return Refused(
                "Deep Rock Galactic is already running. Close it before launching another session.",
                arguments,
                status.Integration);
        }
        if (!status.App.Installed)
        {
            return Refused(
                "Deep Rock Galactic is not installed. Install it through Steam, then run: rl drg status",
                arguments,
                status.Integration);
        }
        if (!status.App.MainPakPresent)
        {
            return Refused(
                "FSD-WindowsNoEditor.pak is missing. Verify the Steam files, then run: rl drg status",
                arguments,
                status.Integration);
        }
        if (status.Integration.Kind == DrgIntegrationKind.Foreign)
        {
            return Refused(
                "A mods_P.pak owned by Mint or another integrator is installed. Remove it or "
                + "replace it with: rl drg mods apply --allow-write --force",
                arguments,
                status.Integration);
        }
        if (status.Integration.Kind == DrgIntegrationKind.Stale)
        {
            return Refused(
                "The installed mod pak is stale. Run: rl drg play --allow-launch --allow-write",
                arguments,
                status.Integration);
        }
        if (status.Integration.Kind == DrgIntegrationKind.Invalid)
        {
            return Refused(
                status.Integration.Detail ?? "The installed mod pak cannot be read.",
                arguments,
                status.Integration);
        }
        if (status.Audit is { ErrorCount: > 0 })
        {
            return Refused(
                $"The active profile has {status.Audit.ErrorCount} audit error(s). Run: "
                + "rl drg mods lint",
                arguments,
                status.Integration);
        }
        if (status.Integration.Installed && !status.MintHookPresent)
        {
            return Refused(
                "The integration pak is installed without its Mint hook. Run: "
                + "rl drg mods apply --allow-write",
                arguments,
                status.Integration);
        }
        if (status.Integration.Installed && !status.MintHookBundled)
        {
            return Refused(
                "The installed Mint hook is not the build Rook ships. Run: "
                + "rl drg mods apply --allow-write --force",
                arguments,
                status.Integration);
        }
        var staleHookLog = false;
        if (status.Integration.Installed)
        {
            var hookLog = DrgHookLog.Inspect(_game.Layout.MintHookLog, true);
            if (hookLog.Status == DrgCheckStatus.Fail)
            {
                if (!DrgHookLog.IsStale(_game.Layout.MintHookLog, _game.Layout.MintHook))
                {
                    return Refused(
                        "The native hook failed on the installed build: " + hookLog.Detail
                        + " Run: rl drg mods apply --allow-write --force",
                        arguments,
                        status.Integration);
                }
                // A failure older than the installed hook describes a previous attempt; the play
                // path resets it before launch, and it must never block the current hook.
                staleHookLog = true;
            }
        }
        var client = _steam;
        if (client is null)
        {
            return Refused(
                "The Steam client was not found. DRG is supported only through Steam; start Steam "
                + "and run: rl drg status",
                arguments,
                status.Integration);
        }
        var effective = new List<string>();
        if (status.Integration.Installed)
            effective.Add("-disablemodding");
        effective.AddRange(arguments);
        var spec = client.LaunchSpec(DrgSteam.AppId, effective);
        var command = Display(spec.Program, spec.Arguments);
        var warning = status.Integration.Installed
            ? "Steam applies your configured launch options as well; Rook never edits them. "
                + "Keep -disablemodding in this launch request, not only in Steam's options."
            : "No Rook integration is installed; the game launches without -disablemodding and "
                + "the built-in mod manager remains authoritative.";
        if (status.MintHookPresent && !status.MintHookBundled)
        {
            warning += " The installed Mint hook is not the build Rook ships; replace it with "
                + "rl drg mods apply --allow-write --force.";
        }
        if (staleHookLog)
        {
            warning += " A previous hook attempt failed before the current hook was installed; "
                + "that log must be reset before the next native attempt.";
        }
        if (!allowLaunch)
        {
            return new DrgLaunchResult(
                false,
                true,
                "preview",
                command,
                null,
                "rl drg play --allow-launch",
                effective,
                warning,
                status.Integration);
        }
        var result = await client.LaunchAsync(DrgSteam.AppId, effective, ct)
            .ConfigureAwait(false);
        return new DrgLaunchResult(
            result.Started,
            false,
            result.Started ? "external-handoff" : "refused",
            command,
            result.Started
                ? null
                : string.IsNullOrWhiteSpace(result.Error)
                    ? "Steam did not accept the launch."
                    : result.Error,
            "rl drg status",
            effective,
            result.Started ? warning : null,
            status.Integration);
    }

    /// <summary>The Steam environment additions a direct process would need; kept for the preview
    /// and for diagnostics even though Steam owns the actual process.</summary>
    public static IReadOnlyDictionary<string, string> Environment() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SteamAppId"] = DrgSteam.EnvironmentId,
            ["SteamGameId"] = DrgSteam.EnvironmentId,
            ["SteamOverlayGameId"] = DrgSteam.EnvironmentId,
        };

    private static DrgLaunchResult Refused(
        string error,
        IReadOnlyList<string> arguments,
        DrgIntegrationState integration) =>
        new(
            false,
            false,
            "refused",
            null,
            error,
            "rl drg status",
            arguments,
            null,
            integration);

    private static string Display(string program, IReadOnlyList<string> arguments) =>
        string.Join(' ', new[] { Quote(program) }.Concat(arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}
