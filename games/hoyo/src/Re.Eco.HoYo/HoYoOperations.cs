using Re.Abi;
using Re.Contracts.Commands;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.HoYo;

/// <summary>The four HoYo use cases exposed to a game's own <c>rl &lt;root&gt;</c> surface. The
/// implementation is descriptor-driven, so two games share it and neither carries a branch.</summary>
public interface IHoYoOperations : IProductOperations;

/// <summary>The local install facts a surface shows without a network read.</summary>
public sealed record HoYoStatusView(
    string? Installation,
    string? Source,
    bool SteamInstall,
    string? Version,
    string? Channel,
    string? SubChannel,
    string? Cps,
    string? SdkVersion,
    string? Branch,
    string? ExplicitRoot,
    string? LatestVersionOverride,
    string? UserData,
    string? Next,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings);

/// <summary>The result of persisting a root or a latest-version override.</summary>
public sealed record HoYoSetupView(
    string? GameDirectory,
    string? LatestVersionOverride,
    bool Found,
    bool Ready,
    string? Version,
    string? Next,
    IReadOnlyList<string> Warnings);

/// <summary>The exact command Play would start, or the launch that was started.</summary>
public sealed record HoYoPlayView(
    string Action,
    string Command,
    bool Started,
    string? Version,
    string? Next,
    string? Detail)
{
    /// <summary>Non-fatal gate warnings observed while preparing a launch.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The official launcher or Steam hand-off the update-open command started.</summary>
public sealed record HoYoOpenView(
    string Action,
    string Command,
    bool Started,
    string? Detail);

/// <summary>Input for the local status read.</summary>
public sealed record HoYoStatusInput();

/// <summary>Input for persisting the explicit root or the latest-version override.</summary>
public sealed record HoYoSetupInput(
    [property: Option("--game-dir", help:
        "The install root that contains the game executable; it is validated before it is "
        + "persisted.")]
    string? GameDirectory = null,
    [property: Flag("--clear", help: "Forget the persisted root and resume default discovery.",
        Effect = ParamEffect.Delete)]
    bool Clear = false,
    [property: Option("--latest-version", help:
        "Pin the available client version used by update checks, bypassing the HYP request.")]
    string? LatestVersion = null,
    [property: Flag("--clear-latest-version", help: "Forget the pinned available version.",
        Effect = ParamEffect.Delete)]
    bool ClearLatestVersion = false);

/// <summary>Input for Play.</summary>
public sealed record HoYoPlayInput(
    [property: Flag("--allow-launch", help:
        "Actually run the mandatory launch gate and start the official launcher or Steam hand-off.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--direct", help:
        "Start the game executable itself instead of the official launcher. This bypasses "
        + "HoYoPlay's ACE and media setup.",
        Effect = ParamEffect.Process)]
    bool Direct = false);

/// <summary>Input for the external update hand-off.</summary>
public sealed record HoYoUpdateOpenInput(
    [property: Flag("--allow-launch", help:
        "Actually start the official launcher or Steam hand-off; without it the command only "
        + "describes the request.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Executes the four HoYo use cases for one descriptor. Nothing here downloads a client:
/// setup persists a validated root, play runs the mandatory launch gate and starts the official
/// launcher (or Steam), and update open starts the official launcher.</summary>
public sealed class HoYoOperations(
    HoYoGameDescriptor game,
    HoYoDiscovery discovery,
    HoYoSettingsStore settings,
    HoYoLauncherFinder launcher,
    IHoYoPlatform platform,
    IGameUpdateGate? updateGate,
    IGameLaunchGate? launchGate,
    IExternalPlaySessions? externalPlays = null) : IHoYoOperations
{
    private readonly HoYoGameDescriptor _game =
        game ?? throw new ArgumentNullException(nameof(game));
    private readonly HoYoDiscovery _discovery =
        discovery ?? throw new ArgumentNullException(nameof(discovery));
    private readonly HoYoSettingsStore _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly HoYoLauncherFinder _launcher =
        launcher ?? throw new ArgumentNullException(nameof(launcher));
    private readonly IHoYoPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly IGameUpdateGate? _updateGate = updateGate;
    private readonly IGameLaunchGate? _launchGate = launchGate;
    private readonly IExternalPlaySessions? _externalPlays = externalPlays;

    /// <inheritdoc />
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                (var name, HoYoStatusInput) when name == StatusOperation =>
                    await StatusAsync(ct).ConfigureAwait(false),
                (var name, HoYoSetupInput value) when name == SetupOperation =>
                    await SetupAsync(value, ct).ConfigureAwait(false),
                (var name, HoYoPlayInput value) when name == PlayOperation =>
                    await PlayAsync(value, ct).ConfigureAwait(false),
                (var name, HoYoUpdateOpenInput value) when name == UpdateOpenOperation =>
                    await OpenAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"HoYo operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private string StatusOperation => $"{_game.ModuleId}.status";

    private string SetupOperation => $"{_game.ModuleId}.setup";

    private string PlayOperation => $"{_game.ModuleId}.play";

    private string UpdateOpenOperation => $"{_game.ModuleId}.update.open";

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var document = await _settings.ReadAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        var next = NextCommand(result);
        var userData = _game.UserDataRoot(_platform.LocalAppData);
        var fields = new List<ResultField>
        {
            new("Installation", install?.Root ?? result.SteamRoot ?? "not found"),
            new("Source", SourceLabel(install)),
            new("Steam install", install?.IsSteam == true ? "yes" : "no"),
            new("Version", install?.Version ?? "unknown"),
            new("Branch", _game.BranchGameId),
            new("User data", userData ?? "unknown"),
            new("Next", next),
        };
        if (install?.Config is { } config)
        {
            fields.Add(new ResultField("Channel", config.Channel ?? "—"));
            fields.Add(new ResultField("Sub channel", config.SubChannel ?? "—"));
            fields.Add(new ResultField("CPS", config.Cps ?? "—"));
            fields.Add(new ResultField("SDK", config.SdkVersion ?? "—"));
        }
        if (document.LatestVersionOverride is { Length: > 0 } pinned)
            fields.Add(new ResultField("Pinned latest", pinned));
        foreach (var problem in result.Problems)
            fields.Add(new ResultField("Problem", problem));
        foreach (var warning in install?.Warnings ?? [])
            fields.Add(new ResultField("Warning", warning));

        return new ProductCommandResult(
            true,
            fields,
            new HoYoStatusView(
                install?.Root ?? result.SteamRoot,
                SourceLabel(install),
                install?.IsSteam == true,
                install?.Version,
                install?.Config?.Channel,
                install?.Config?.SubChannel,
                install?.Config?.Cps,
                install?.Config?.SdkVersion,
                _game.BranchGameId,
                result.ExplicitRoot,
                document.LatestVersionOverride,
                userData,
                next,
                result.Problems,
                install?.Warnings ?? []));
    }

    private async Task<ProductCommandResult> SetupAsync(
        HoYoSetupInput input,
        CancellationToken ct)
    {
        var gameDirectory = string.IsNullOrWhiteSpace(input.GameDirectory)
            ? null
            : input.GameDirectory.Trim();
        if (gameDirectory is not null && input.Clear)
        {
            return ProductCommandResult.Refusal(
                $"{_game.ModuleId}.setup-conflict",
                "--game-dir and --clear cannot be used together.");
        }

        string? fullPath = null;
        if (gameDirectory is not null)
        {
            try
            {
                fullPath = Path.GetFullPath(gameDirectory);
            }
            catch (Exception exception) when (
                exception is ArgumentException or NotSupportedException
                    or PathTooLongException or System.Security.SecurityException)
            {
                return ProductCommandResult.Refusal(
                    $"{_game.ModuleId}.setup-invalid",
                    $"'{gameDirectory}' is not a usable path: {exception.Message}");
            }

            var candidate = HoYoInstall.Inspect(
                _game, fullPath, HoYoInstallKind.Owned, HoYoInstallSource.Explicit);
            if (!candidate.IsUsable)
            {
                return ProductCommandResult.Refusal(
                    $"{_game.ModuleId}.setup-invalid",
                    $"'{fullPath}' does not look like a {_game.DisplayName} install: "
                    + string.Join(" ", candidate.Problems));
            }
        }

        string? pinnedLatest = null;
        if (input.LatestVersion is { } latest)
        {
            var value = latest.Trim();
            if (value.Length == 0
                || value.Length > 64
                || value.Any(character =>
                    char.IsWhiteSpace(character) || char.IsControl(character)))
            {
                return ProductCommandResult.Refusal(
                    $"{_game.ModuleId}.setup-invalid",
                    "--latest-version must be one non-empty version token of at most 64 "
                    + "characters without whitespace.");
            }

            pinnedLatest = value;
        }

        if (fullPath is not null)
            await _settings.SetGameDirectoryAsync(fullPath, ct).ConfigureAwait(false);
        if (input.Clear)
            await _settings.SetGameDirectoryAsync(null, ct).ConfigureAwait(false);
        if (pinnedLatest is not null)
            await _settings.SetLatestVersionOverrideAsync(pinnedLatest, ct).ConfigureAwait(false);
        if (input.ClearLatestVersion)
            await _settings.SetLatestVersionOverrideAsync(null, ct).ConfigureAwait(false);

        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var document = await _settings.ReadAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        var warnings = new List<string>(result.Problems);
        if (install is not null)
            warnings.AddRange(install.Warnings);
        var next = NextCommand(result);
        var fields = new List<ResultField>
        {
            new("Game directory", install?.Root ?? result.SteamRoot ?? "not found"),
            new("Found", result.Found ? "yes" : "no"),
            new("Ready", result.Ready ? "yes" : "no"),
            new("Version", install?.Version ?? "unknown"),
            new("Pinned latest", document.LatestVersionOverride ?? "—"),
            new("Next", next),
        };
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));

        return new ProductCommandResult(
            true,
            fields,
            new HoYoSetupView(
                document.GameDirectory,
                document.LatestVersionOverride,
                result.Found,
                result.Ready,
                install?.Version,
                next,
                warnings));
    }

    private async Task<ProductCommandResult> PlayAsync(
        HoYoPlayInput input,
        CancellationToken ct)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        if (install is null)
        {
            var error = new ProductError(
                $"{_game.ModuleId}.not-installed",
                $"{_game.DisplayName} was not found. Point Rook at the install first.",
                _game.SetupCommand);
            return PlayRefusal(version: null, error);
        }

        if (!install.IsSteam && !install.IsUsable)
        {
            var error = new ProductError(
                $"{_game.ModuleId}.install-incomplete",
                $"The install at '{install.Root}' is incomplete: "
                + string.Join(" ", install.Problems) + ".",
                _game.VerifyCommand);
            return PlayRefusal(install.Version, error);
        }

        if (!input.AllowLaunch)
        {
            var preview = PreviewTarget(install, input.Direct);
            if (preview.Refusal is { } previewRefusal)
                return previewRefusal;
            var consent = $"rl {_game.ModuleId} play --allow-launch"
                + (input.Direct ? " --direct" : string.Empty);
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Action", "preview"),
                    new ResultField("Command", preview.Command),
                    new ResultField("Version", install.Version ?? "unknown"),
                    new ResultField("Consent", consent),
                    new ResultField("Next", NextCommand(result)),
                ],
                new HoYoPlayView(
                    "preview",
                    preview.Command,
                    Started: false,
                    install.Version,
                    NextCommand(result),
                    input.Direct
                        ? "The mandatory update gate runs only with --allow-launch; --direct "
                            + "starts the game executable and bypasses HoYoPlay's ACE/media setup."
                        : "The mandatory update gate runs only with --allow-launch."));
        }

        var (gateRefusal, gateWarnings) = await GateAsync(install, ct).ConfigureAwait(false);
        if (gateRefusal is not null)
            return gateRefusal;

        var target = StartTarget(install, input.Direct);
        if (target.Refusal is { } refusal)
            return refusal;

        var start = _platform.Start(new HoYoProcessRequest(
            target.Command,
            WorkingDirectory: target.WorkingDirectory,
            ShellExecute: target.ShellExecute,
            HandoffName: target.Steam ? HoYoExternalLaunchables.SteamUri : null));
        if (!start.Started)
        {
            var error = new ProductError(
                $"{_game.ModuleId}.launch-failed",
                start.Error ?? $"The host did not start '{target.Command}'.",
                NextCommand(result));
            return PlayRefusal(install.Version, error, gateWarnings);
        }

        var sessionWarning = await RecordExternalSessionAsync(
            install, target, input.Direct, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Action", "external-handoff"),
            new("Command", target.Command),
            new("Started", "yes"),
            new("Version", install.Version ?? "unknown"),
        };
        if (sessionWarning is not null)
            fields.Add(new ResultField("Play session", sessionWarning));
        if (target.Steam)
        {
            fields.Add(new ResultField(
                "Detail",
                "Steam owns the process and its own update flow; Rook does not track its exit."));
        }
        else if (input.Direct)
        {
            fields.Add(new ResultField(
                "Detail",
                "Direct launch bypasses HoYoPlay's ACE and media setup; the official launcher "
                + "hand-off is the normal path."));
        }

        foreach (var warning in gateWarnings)
            fields.Add(new ResultField("Update check", warning));
        return new ProductCommandResult(
            true,
            fields,
            new HoYoPlayView(
                "external-handoff",
                target.Command,
                Started: true,
                install.Version,
                null,
                target.Steam
                    ? "Steam owns the process; the mandatory version is enforced before this hand-off."
                    : input.Direct
                        ? "Started the game executable directly; HoYoPlay's ACE/media setup was "
                            + "bypassed."
                        : "HoYoPlay owns the launch and applies its own update before the game.")
            {
                Warnings = gateWarnings.ToArray(),
            });
    }

    private async Task<ProductCommandResult> OpenAsync(
        HoYoUpdateOpenInput input,
        CancellationToken ct)
    {
        var result = await _discovery.DiscoverAsync(ct).ConfigureAwait(false);
        if (result.Install is { IsSteam: true } install)
        {
            if (_game.SteamRunUrl is not { } steamUrl)
            {
                return ProductCommandResult.Refusal(
                    $"{_game.ModuleId}.platform-unsupported",
                    $"{_game.DisplayName} has no verified Steam hand-off on this build.");
            }

            if (!input.AllowLaunch)
            {
                return OpenPreview(
                    steamUrl,
                    "Steam owns this install and will apply its own update before launch.");
            }

            var start = _platform.Start(new HoYoProcessRequest(
                steamUrl,
                ShellExecute: true,
                HandoffName: HoYoExternalLaunchables.SteamUri));
            if (!start.Started)
            {
                return ProductCommandResult.Failed(new ProductError(
                    $"{_game.ModuleId}.launch-failed",
                    start.Error ?? "The host did not open the Steam client.",
                    _game.UpdateCommand));
            }

            var steamTarget = new LaunchTarget(
                steamUrl, null, true, Steam: true, null);
            var sessionWarning = await RecordExternalSessionAsync(
                install, steamTarget, direct: false, ct).ConfigureAwait(false);
            var fields = new List<ResultField>
            {
                new("Action", "external-handoff"),
                new("Command", steamUrl),
                new("Started", "yes"),
                new(
                    "Detail",
                    "Steam owns this install and will apply its own update before launch."),
            };
            if (sessionWarning is not null)
                fields.Add(new ResultField("Play session", sessionWarning));
            return new ProductCommandResult(
                true,
                fields,
                new HoYoOpenView(
                    "external-handoff",
                    steamUrl,
                    Started: true,
                    "Steam owns this install and will apply its own update before launch."));
        }

        var found = _launcher.Find();
        if (found is null)
        {
            return ProductCommandResult.Refusal(
                $"{_game.ModuleId}.launcher-missing",
                $"Neither HYP.exe nor Launcher.exe was found under the documented HoYoPlay roots "
                + $"({string.Join(", ", _discovery.LauncherRoots())}). Install the official HoYoPlay "
                + "launcher, or use a Steam install so Rook can hand the update to Steam.");
        }

        if (!_launcher.Supported)
        {
            return ProductCommandResult.Refusal(
                $"{_game.ModuleId}.platform-unsupported",
                $"The official HoYoPlay launcher '{found.Path}' is a Windows program and cannot be "
                + "started on this host. Use a Windows host or a Steam install.");
        }

        if (!input.AllowLaunch)
        {
            return OpenPreview(
                found.Path,
                "HoYoPlay owns the Sophon patch transport and updates the client before it "
                + "starts the game.");
        }

        var launch = _platform.Start(new HoYoProcessRequest(
            found.Path, WorkingDirectory: found.Root));
        return launch.Started
            ? new ProductCommandResult(
                true,
                [
                    new ResultField("Action", "external-handoff"),
                    new ResultField("Command", found.Path),
                    new ResultField("Started", "yes"),
                    new ResultField(
                        "Detail",
                        "HoYoPlay owns the Sophon patch transport and updates the client before "
                        + "it starts the game."),
                ],
                new HoYoOpenView(
                    "external-handoff",
                    found.Path,
                    Started: true,
                    "HoYoPlay owns the Sophon patch transport."))
            : ProductCommandResult.Failed(new ProductError(
                $"{_game.ModuleId}.launch-failed",
                launch.Error ?? $"The host did not start '{found.Path}'.",
                _game.UpdateCommand));
    }

    private ProductCommandResult OpenPreview(string command, string detail) =>
        new(
            true,
            [
                new ResultField("Action", "preview"),
                new ResultField("Command", command),
                new ResultField("Started", "no"),
                new ResultField("Consent", $"rl {_game.ModuleId} update open --allow-launch"),
                new ResultField("Detail", detail),
            ],
            new HoYoOpenView(
                "preview",
                command,
                Started: false,
                detail));

    private async Task<(ProductCommandResult? Refusal, List<string> Warnings)> GateAsync(
        HoYoInstall install,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        if (_launchGate is not null)
        {
            var decision = await _launchGate
                .PrepareLaunchAsync(_game.EcosystemId, null, ct)
                .ConfigureAwait(false);
            warnings.AddRange(decision.Warnings);
            if (decision.Allowed)
                return (null, warnings);

            var next = string.IsNullOrWhiteSpace(decision.Next)
                ? _game.UpdateCommand
                : decision.Next;
            var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                ? $"The installed {_game.DisplayName} client is not the required version."
                : decision.BlockingReason;
            return (PlayRefusal(install.Version, new ProductError(
                $"{_game.ModuleId}.update-required",
                reason,
                next), warnings), warnings);
        }

        if (_updateGate is not null)
        {
            var gate = await _updateGate
                .PrepareLaunchAsync(_game.EcosystemId, null, ct)
                .ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(gate.Warning))
                warnings.Add(gate.Warning);
            if (!gate.Satisfied)
            {
                var next = string.IsNullOrWhiteSpace(gate.Next)
                    ? _game.UpdateCommand
                    : gate.Next;
                var reason = string.IsNullOrWhiteSpace(gate.BlockingReason)
                    ? $"The installed {_game.DisplayName} client is not the required version."
                    : gate.BlockingReason;
                return (PlayRefusal(install.Version, new ProductError(
                    $"{_game.ModuleId}.update-required",
                    reason,
                    next,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["installed"] = gate.InstalledVersion ?? "unknown",
                        ["required"] = gate.RequiredVersion ?? "unknown",
                    }), warnings), warnings);
            }
        }

        return (null, warnings);
    }

    /// <summary>A refused Play result with a typed view whose Next names the continuation and
    /// a command-free diagnostic message.</summary>
    private static ProductCommandResult PlayRefusal(
        string? version,
        ProductError error,
        IReadOnlyList<string>? warnings = null)
    {
        var view = new HoYoPlayView(
            "refused",
            string.Empty,
            Started: false,
            version,
            error.Next,
            error.Message)
        {
            Warnings = warnings?.ToArray() ?? [],
        };
        var fields = new List<ResultField>
        {
            new("Error code", error.Code),
            new("Error", error.Message),
        };
        if (warnings is not null)
            fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
        if (!string.IsNullOrWhiteSpace(error.Next))
            fields.Add(new ResultField("Next", error.Next));
        return new ProductCommandResult(false, fields, view) { Error = error };
    }

    private async Task<string?> RecordExternalSessionAsync(
        HoYoInstall install,
        LaunchTarget target,
        bool direct,
        CancellationToken ct)
    {
        if (_externalPlays is null)
            return null;

        var start = new PlaySessionStart(
            GameId: _game.EcosystemId,
            GameName: _game.DisplayName,
            InstanceId: _game.InstanceId,
            Version: install.Version,
            Source: PlaySessionSources.External,
            Tracking: PlayTrackingModes.External);
        var watch = new ExternalPlayWatch(start, ProcessEvidence(target, direct));
        try
        {
            await _externalPlays.BeginAsync(watch, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return "The hand-off started, but the external play session was not recorded: "
                + exception.Message;
        }
    }

    /// <summary>The process identity the watcher can verify. A Steam URL itself starts the game
    /// through Steam, so only the known game executable is evidence. A direct start runs that same
    /// executable. The HoYoPlay launcher hand-off names the launcher that was started and the game
    /// executable it launches.</summary>
    private ProcessQuerySpec ProcessEvidence(LaunchTarget target, bool direct)
    {
        var names = new List<string>();
        if (!target.Steam && !direct && !string.IsNullOrWhiteSpace(target.Command))
        {
            var launcherName = Path.GetFileName(target.Command);
            if (!string.IsNullOrWhiteSpace(launcherName))
                names.Add(launcherName);
        }

        if (!names.Contains(_game.ExecutableName, StringComparer.OrdinalIgnoreCase))
            names.Add(_game.ExecutableName);
        return new ProcessQuerySpec(names);
    }

    private LaunchTarget PreviewTarget(HoYoInstall install, bool direct)
    {
        if (install.IsSteam)
        {
            if (direct)
                return SteamDirectRefusal(install);
            return _game.SteamRunUrl is { } steamUrl
                ? new LaunchTarget(steamUrl, null, true, Steam: true, null)
                : Unsupported(install, "Steam hand-off is not available for this game.");
        }

        if (direct)
        {
            return _platform.IsWindows
                ? new LaunchTarget(
                    install.Executable!, install.Root, false, Steam: false, null)
                : Unsupported(
                    install,
                    $"{_game.ExecutableName} is a Windows client and cannot run on this host.");
        }

        var found = _launcher.Find();
        var command = found?.Path
            ?? Path.Combine(_discovery.LauncherRoots().FirstOrDefault() ?? "HoYoPlay", "HYP.exe");
        return new LaunchTarget(command, found?.Root, false, Steam: false, null);
    }

    private LaunchTarget StartTarget(HoYoInstall install, bool direct)
    {
        if (install.IsSteam)
        {
            if (direct)
                return SteamDirectRefusal(install);
            return _game.SteamRunUrl is { } steamUrl
                ? new LaunchTarget(steamUrl, null, true, Steam: true, null)
                : Unsupported(install, "Steam hand-off is not available for this game.");
        }

        if (direct)
        {
            return _platform.IsWindows
                ? new LaunchTarget(
                    install.Executable!, install.Root, false, Steam: false, null)
                : Unsupported(
                    install,
                    $"{_game.ExecutableName} is a Windows client and cannot run on this host. "
                    + "Use a Windows host, or install the game through Steam so Rook can hand the "
                    + "launch to Steam.");
        }

        var found = _launcher.Find();
        if (found is null)
        {
            var next = $"rl {_game.ModuleId} play --allow-launch --direct";
            var error = new ProductError(
                $"{_game.ModuleId}.launcher-missing",
                "Neither HYP.exe nor Launcher.exe was found under the documented HoYoPlay "
                + $"roots ({string.Join(", ", _discovery.LauncherRoots())}). Install the "
                + "official launcher, or use the direct launch on a supported host.",
                next);
            return new LaunchTarget(
                string.Empty,
                null,
                false,
                Steam: false,
                PlayRefusal(install.Version, error));
        }

        if (!_launcher.Supported)
        {
            return Unsupported(
                install,
                $"The official HoYoPlay launcher '{found.Path}' is a Windows program and cannot be "
                + "started on this host. Use a Windows host or direct launch on a supported host.");
        }

        return new LaunchTarget(found.Path, found.Root, false, Steam: false, null);
    }

    private LaunchTarget SteamDirectRefusal(HoYoInstall install)
    {
        var next = _game.PlayCommand;
        var message = $"Steam owns this {_game.DisplayName} install, so --direct cannot start a "
            + "game executable Rook does not own. Use the Steam hand-off instead.";
        var error = new ProductError(
            $"{_game.ModuleId}.steam-direct-unsupported",
            message,
            next);
        return new LaunchTarget(
            string.Empty,
            null,
            false,
            Steam: true,
            PlayRefusal(install.Version, error));
    }

    private LaunchTarget Unsupported(HoYoInstall install, string message)
    {
        var error = new ProductError(
            $"{_game.ModuleId}.platform-unsupported",
            message);
        return new LaunchTarget(
            string.Empty,
            null,
            false,
            Steam: false,
            PlayRefusal(install.Version, error));
    }

    private string NextCommand(HoYoDiscoveryResult result)
    {
        var install = result.Install;
        if (install is null)
            return _game.SetupCommand;
        if (install.IsSteam && !install.Located)
            return _game.UpdateCommand;
        if (!install.IsUsable)
            return _game.VerifyCommand;
        return _game.PlayCommand;
    }

    private string SourceLabel(HoYoInstall? install) => install?.Source switch
    {
        HoYoInstallSource.Explicit => "explicit",
        HoYoInstallSource.Default => "default",
        HoYoInstallSource.Environment => _game.GameDirectoryVariable,
        HoYoInstallSource.Steam => "steam",
        _ => "not found",
    };

    private readonly record struct LaunchTarget(
        string Command,
        string? WorkingDirectory,
        bool ShellExecute,
        bool Steam,
        ProductCommandResult? Refusal);
}
