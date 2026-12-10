using Re.Abi;
using Re.Eco.Honkai;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Honkai;

/// <summary>Registers the Honkai command surface. The adapter turns local facts and external
/// hand-offs into the shared product result shape; the platform still owns discovery of the game's
/// update and verify capabilities from <see cref="HonkaiGameStatus"/>.</summary>
internal sealed class HonkaiProductPlugin(
    HonkaiDiscovery discovery,
    HonkaiSettingsStore settings,
    HonkaiLauncherFinder launcher,
    IHonkaiPlatform platform,
    IGameUpdateGate? updateGate) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.honkai");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IHonkaiOperations>(_ => new HonkaiOperations(
            discovery, settings, launcher, platform, updateGate));
        builder.AddCommandsFromAssembly(
            typeof(HonkaiProductPlugin).Assembly, typeof(IHonkaiOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Executes the four Honkai use cases. Nothing here downloads a client: setup persists a
/// validated root, play runs the mandatory gate and starts an existing client, and update open
/// starts the official launcher.</summary>
internal sealed class HonkaiOperations(
    HonkaiDiscovery discovery,
    HonkaiSettingsStore settings,
    HonkaiLauncherFinder launcher,
    IHonkaiPlatform platform,
    IGameUpdateGate? updateGate) : IHonkaiOperations
{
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
                ("honkai.status", HonkaiStatusInput) => await StatusAsync(ct).ConfigureAwait(false),
                ("honkai.setup", HonkaiSetupInput value) =>
                    await SetupAsync(value, ct).ConfigureAwait(false),
                ("honkai.play", HonkaiPlayInput value) =>
                    await PlayAsync(value, ct).ConfigureAwait(false),
                ("honkai.update.open", HonkaiUpdateOpenInput) =>
                    await OpenAsync(ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Honkai operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var document = await settings.ReadAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        var next = NextCommand(result);
        var userData = string.IsNullOrWhiteSpace(platform.LocalAppData)
            ? null
            : HonkaiIdentity.UserDataRoot(platform.LocalAppData);
        var fields = new List<ResultField>
        {
            new("Installation", install?.Root ?? result.SteamRoot ?? "not found"),
            new("Source", SourceLabel(install)),
            new("Steam install", install?.IsSteam == true ? "yes" : "no"),
            new("Version", install?.Version ?? "unknown"),
            new("Branch", HonkaiIdentity.SupportedBranchId),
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
            new HonkaiStatusView(
                install?.Root ?? result.SteamRoot,
                SourceLabel(install),
                install?.IsSteam == true,
                install?.Version,
                install?.Config?.Channel,
                install?.Config?.SubChannel,
                install?.Config?.Cps,
                install?.Config?.SdkVersion,
                HonkaiIdentity.SupportedBranchId,
                result.ExplicitRoot,
                document.LatestVersionOverride,
                userData,
                next,
                result.Problems,
                install?.Warnings ?? []));
    }

    private async Task<ProductCommandResult> SetupAsync(
        HonkaiSetupInput input,
        CancellationToken ct)
    {
        var gameDirectory = string.IsNullOrWhiteSpace(input.GameDirectory)
            ? null
            : input.GameDirectory.Trim();
        if (gameDirectory is not null && input.Clear)
        {
            return ProductCommandResult.Refusal(
                "honkai.setup-conflict",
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
                    "honkai.setup-invalid",
                    $"'{gameDirectory}' is not a usable path: {exception.Message}");
            }

            var candidate = HonkaiInstall.Inspect(
                fullPath, HonkaiInstallKind.Owned, HonkaiInstallSource.Explicit);
            if (!candidate.IsUsable)
            {
                return ProductCommandResult.Refusal(
                    "honkai.setup-invalid",
                    $"'{fullPath}' does not look like a Honkai Impact 3rd install: "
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
                    "honkai.setup-invalid",
                    "--latest-version must be one non-empty version token of at most 64 "
                    + "characters without whitespace.");
            }

            pinnedLatest = value;
        }

        if (fullPath is not null)
            await settings.SetGameDirectoryAsync(fullPath, ct).ConfigureAwait(false);
        if (input.Clear)
            await settings.SetGameDirectoryAsync(null, ct).ConfigureAwait(false);
        if (pinnedLatest is not null)
            await settings.SetLatestVersionOverrideAsync(pinnedLatest, ct).ConfigureAwait(false);
        if (input.ClearLatestVersion)
            await settings.SetLatestVersionOverrideAsync(null, ct).ConfigureAwait(false);

        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var document = await settings.ReadAsync(ct).ConfigureAwait(false);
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
            new HonkaiSetupView(
                document.GameDirectory,
                document.LatestVersionOverride,
                result.Found,
                result.Ready,
                install?.Version,
                next,
                warnings));
    }

    private async Task<ProductCommandResult> PlayAsync(
        HonkaiPlayInput input,
        CancellationToken ct)
    {
        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        if (install is null)
        {
            return ProductCommandResult.Refusal(
                "honkai.not-installed",
                "Honkai Impact 3rd was not found. Point Rook at the install first: "
                + HonkaiGameStatus.SetupCommand);
        }

        if (!install.IsSteam && !install.IsUsable)
        {
            return ProductCommandResult.Refusal(
                "honkai.install-incomplete",
                $"The install at '{install.Root}' is incomplete: "
                + string.Join(" ", install.Problems)
                + " Run: " + HonkaiGameStatus.VerifyCommand);
        }

        if (!input.AllowLaunch)
        {
            var previewTarget = Target(install);
            if (previewTarget.Refusal is { } previewRefusal)
                return previewRefusal;
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Action", "preview"),
                    new ResultField("Command", previewTarget.Command),
                    new ResultField("Version", install.Version ?? "unknown"),
                    new ResultField("Consent", "rl honkai play --allow-launch"),
                    new ResultField("Next", NextCommand(result)),
                ],
                new HonkaiPlayView(
                    "preview",
                    previewTarget.Command,
                    Started: false,
                    install.Version,
                    NextCommand(result),
                    "The mandatory update gate runs only with --allow-launch."));
        }

        GameUpdateGate? gate = null;
        if (updateGate is not null)
        {
            gate = await updateGate.PrepareLaunchAsync(
                HonkaiGameStatus.EcosystemId, null, ct).ConfigureAwait(false);
            if (!gate.Satisfied)
            {
                var next = string.IsNullOrWhiteSpace(gate.Next)
                    ? HonkaiIdentity.ExternalUpdateCommand
                    : gate.Next;
                var reason = string.IsNullOrWhiteSpace(gate.BlockingReason)
                    ? "The installed Honkai Impact 3rd client is not the required version."
                    : gate.BlockingReason;
                return ProductCommandResult.Failed(new ProductError(
                    "honkai.update-required",
                    $"{reason} Run: {next}",
                    next,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["installed"] = gate.InstalledVersion ?? "unknown",
                        ["required"] = gate.RequiredVersion ?? "unknown",
                    }));
            }
        }

        var target = Target(install);
        if (target.Refusal is { } refusal)
            return refusal;

        var start = platform.Start(new HonkaiProcessRequest(
            target.Command,
            WorkingDirectory: target.WorkingDirectory,
            ShellExecute: target.Steam));
        if (!start.Started)
        {
            return ProductCommandResult.Failed(new ProductError(
                "honkai.launch-failed",
                start.Error ?? $"The host did not start '{target.Command}'.",
                NextCommand(result)));
        }

        var fields = new List<ResultField>
        {
            new("Action", "external-handoff"),
            new("Command", target.Command),
            new("Started", "yes"),
            new("Version", install.Version ?? "unknown"),
        };
        if (target.Steam)
        {
            fields.Add(new ResultField(
                "Detail",
                "Steam owns the process and its own update flow; Rook does not track its exit."));
        }

        if (gate?.Warning is { Length: > 0 } warning)
            fields.Add(new ResultField("Update check", warning));
        return new ProductCommandResult(
            true,
            fields,
            new HonkaiPlayView(
                "external-handoff",
                target.Command,
                Started: true,
                install.Version,
                null,
                target.Steam
                    ? "Steam owns the process; the mandatory version is enforced before this hand-off."
                    : null));
    }

    private (string Command, string? WorkingDirectory, bool Steam,
        ProductCommandResult? Refusal) Target(HonkaiInstall install)
    {
        if (install.IsSteam)
            return (HonkaiIdentity.SteamRunUrl, null, true, null);
        if (platform.IsWindows)
            return (install.Executable!, install.Root, false, null);

        return (string.Empty, null, false, ProductCommandResult.Refusal(
            "honkai.platform-unsupported",
            "BH3.exe is a Windows client and cannot run on this host. Use a Windows host, or "
            + "install the game through Steam so rl can hand the launch to Steam."));
    }

    private async Task<ProductCommandResult> OpenAsync(CancellationToken ct)
    {
        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        if (result.Install?.IsSteam == true)
        {
            var start = platform.Start(new HonkaiProcessRequest(
                HonkaiIdentity.SteamRunUrl, ShellExecute: true));
            return start.Started
                ? new ProductCommandResult(
                    true,
                    [
                        new ResultField("Action", "external-handoff"),
                        new ResultField("Command", HonkaiIdentity.SteamRunUrl),
                        new ResultField("Started", "yes"),
                        new ResultField(
                            "Detail",
                            "Steam owns this install and will apply its own update before launch."),
                    ],
                    new HonkaiOpenView(
                        "external-handoff",
                        HonkaiIdentity.SteamRunUrl,
                        Started: true,
                        "Steam owns this install and will apply its own update before launch."))
                : ProductCommandResult.Failed(new ProductError(
                    "honkai.launch-failed",
                    start.Error ?? "The host did not open the Steam client.",
                    HonkaiIdentity.ExternalUpdateCommand));
        }

        var found = launcher.Find();
        if (found is null)
        {
            return ProductCommandResult.Refusal(
                "honkai.launcher-missing",
                "Neither HYP.exe nor Launcher.exe was found under the documented HoYoPlay roots "
                + $"({string.Join(", ", discovery.LauncherRoots())}). Install the official HoYoPlay "
                + "launcher, or use a Steam install so rl can hand the update to Steam.");
        }

        if (!launcher.Supported)
        {
            return ProductCommandResult.Refusal(
                "honkai.platform-unsupported",
                $"The official HoYoPlay launcher '{found.Path}' is a Windows program and cannot be "
                + "started on this host. Use a Windows host or a Steam install.");
        }

        var launch = platform.Start(new HonkaiProcessRequest(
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
                new HonkaiOpenView(
                    "external-handoff",
                    found.Path,
                    Started: true,
                    "HoYoPlay owns the Sophon patch transport."))
            : ProductCommandResult.Failed(new ProductError(
                "honkai.launch-failed",
                launch.Error ?? $"The host did not start '{found.Path}'.",
                HonkaiIdentity.ExternalUpdateCommand));
    }

    private static string NextCommand(HonkaiDiscoveryResult result)
    {
        var install = result.Install;
        if (install is null)
            return HonkaiGameStatus.SetupCommand;
        if (install.IsSteam && !install.Located)
            return HonkaiIdentity.ExternalUpdateCommand;
        if (!install.IsUsable)
            return HonkaiGameStatus.VerifyCommand;
        return HonkaiGameStatus.PlayCommand;
    }

    private static string SourceLabel(HonkaiInstall? install) => install?.Source switch
    {
        HonkaiInstallSource.Explicit => "explicit",
        HonkaiInstallSource.Default => "default",
        HonkaiInstallSource.Environment => "RL_HONKAI_DIR",
        HonkaiInstallSource.Steam => "steam",
        _ => "not found",
    };
}
