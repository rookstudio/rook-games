using System.Globalization;
using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>Hands a DRG launch to Steam. The game is a Windows UE4 build; there is no native Linux
/// executable, so Proton (and Steam ownership of the process) is the only supported route. A
/// separately installed provider may supply additional launch arguments.</summary>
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
        var integration = status.Provider ?? _game.ProviderSnapshot;
        if (integration.Refusal is { } providerRefusal)
        {
            return Refused(providerRefusal, arguments, status.Integration);
        }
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
        var provider = integration.HasProvider;
        var managed = status.Integration.Installed
            && status.Integration.Kind != DrgIntegrationKind.Foreign;
        if (provider && status.Integration.Kind == DrgIntegrationKind.Foreign)
        {
            return Refused(
                "The installed mods_P.pak is not managed by this module. Remove it or replace it "
                + "with: rl drg mods apply --allow-write --force",
                arguments,
                status.Integration);
        }
        if (managed && status.Integration.Kind == DrgIntegrationKind.Stale)
        {
            return Refused(
                "The installed mod pak is stale. Run: rl drg play --allow-launch --allow-write",
                arguments,
                status.Integration);
        }
        if (managed && status.Integration.Kind == DrgIntegrationKind.Invalid)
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
        if (provider && managed && !status.RuntimeFilePresent)
        {
            return Refused(
                "The integration pak is installed without its runtime file.",
                arguments,
                status.Integration);
        }
        if (provider && managed && !status.RuntimeFileCurrent)
        {
            return Refused(
                "The installed runtime file is not current for this integration.",
                arguments,
                status.Integration);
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
        var providerArguments = integration.Provider?.LaunchArguments ?? [];
        var invalid = providerArguments.FirstOrDefault(
            argument => !DrgIntegrationPoint.IsAllowedLaunchArgument(argument));
        if (invalid is not null)
        {
            return Refused(
                $"The DRG integration provider supplied launch argument '{invalid}', which is "
                + "not in the provider allowlist.",
                arguments,
                status.Integration);
        }
        var effective = new List<string>();
        if (managed && provider)
            effective.AddRange(providerArguments);
        effective.AddRange(arguments);
        var spec = client.LaunchSpec(DrgSteam.AppId, effective);
        var command = Display(spec.Program, spec.Arguments);
        var warning = managed
            ? provider
                ? "Steam applies your configured launch options as well; Rook never edits them. "
                    + "The external provider supplied additional launch arguments."
                : "The installed mod pak is managed by Rook; no external provider supplied "
                    + "additional launch arguments."
            : "No managed integration is installed; the game launches with Steam's own "
                + "launch options.";
        if (status.Integration.Kind == DrgIntegrationKind.Foreign)
        {
            warning += " An external mods_P.pak is present; this module does not manage it.";
        }
        if (status.RuntimeFilePresent && !provider)
        {
            warning += " A runtime file is present in FSD/Binaries/Win64; this module does not manage it.";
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
