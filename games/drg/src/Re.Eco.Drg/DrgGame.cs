using Re.Abi;
using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>Read-only DRG discovery over Steam, the install, the active profile and the integration
/// pak. The status path never throws when Steam, the app or a profile is absent.</summary>
public sealed class DrgGame(
    DrgLayout layout,
    SteamEnvironment? environment,
    SteamDiscoveryReport? discovery,
    DrgProfiles profiles,
    DrgIntegrator integrator,
    Func<bool>? isGameRunning = null)
{
    private readonly Func<bool> _isGameRunning = isGameRunning ?? DrgProcess.IsRunning;

    /// <summary>The launcher and game layout this status reads.</summary>
    public DrgLayout Layout { get; } = layout;

    /// <summary>The named profile store this status and the commands share.</summary>
    public DrgProfiles Profiles => profiles;

    /// <summary>The discovered Steam environment, or null when Steam is absent.</summary>
    public SteamEnvironment? Environment { get; } = environment;

    /// <summary>True when a separately installed provider supplied the external integration plan.</summary>
    internal bool HasIntegrationProvider => integrator.HasProvider;

    /// <summary>The provider point's status; Ready also covers the valid no-provider case.</summary>
    internal ExtensionPointStatus IntegrationStatus => integrator.ProviderStatus;

    /// <summary>True when the provider slot refused its candidates and a write must not fall
    /// back to a plain pak.</summary>
    internal bool IntegrationBlocked => IntegrationStatus != ExtensionPointStatus.Ready;

    /// <summary>The cached provider snapshot for a caller that did not receive one in a status.</summary>
    internal DrgIntegrationSnapshot ProviderSnapshot => integrator.Snapshot();

    /// <summary>Refreshes the provider point for an operation that carries its own status.</summary>
    internal Task RefreshProviderAsync(CancellationToken ct) =>
        integrator.RefreshProviderAsync(ct).AsTask();

    /// <summary>Additional Steam arguments supplied by the external provider, restricted to the
    /// exact allowlist so a provider cannot smuggle an arbitrary launch option into Steam.</summary>
    internal IReadOnlyList<string> IntegrationLaunchArguments
    {
        get
        {
            var arguments = integrator.Snapshot().Descriptor?.LaunchArguments ?? [];
            var invalid = arguments.FirstOrDefault(
                argument => !DrgIntegrationPoint.IsAllowedLaunchArgument(argument));
            if (invalid is not null)
            {
                throw new DrgIntegrationException(
                    "drg.provider-launch-args",
                    $"The DRG integration provider supplied launch argument '{invalid}', which is "
                    + "not in the provider allowlist.");
            }
            return arguments;
        }
    }

    /// <summary>What Steam discovery searched, including when no root was found.</summary>
    public SteamDiscoveryReport? Discovery { get; } = discovery;

    /// <summary>Refreshes the provider contract point, then reads only local Steam manifests,
    /// profile documents and pak markers.</summary>
    public async Task<DrgStatus> StatusAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
        var providerSnapshot = integrator.Snapshot();
        var app = AppState();
        var activeName = profiles.ActiveName ?? DrgProfiles.DefaultName;
        var document = profiles.TryRead(activeName);
        var summary = profiles.List().FirstOrDefault(profile => string.Equals(
            profile.Name, activeName, StringComparison.Ordinal));
        var integration = await integrator
            .InspectAsync(activeName, providerSnapshot, includeDigest: false, ct)
            .ConfigureAwait(false);
        var launch = Environment?.Root is { Length: > 0 } root
            ? SteamLaunchConfigurationProbe.Inspect(root, DrgSteam.AppId, Environment.Libraries)
            : null;
        var running = _isGameRunning();
        var enabled = document?.Mods.Count(mod => mod.Enabled) ?? 0;
        var audit = document is null
            ? null
            : await DrgAudit.AnalyzeAsync(Layout, integrator.Codec, document, ct: ct)
                .ConfigureAwait(false);
        var warnings = new List<string>();
        if (providerSnapshot.Refusal is { } providerRefusal)
            warnings.Add(providerRefusal);
        if (document is null && File.Exists(Layout.ProfileFile(activeName)))
        {
            warnings.Add(
                $"Profile '{activeName}' cannot be read; repair or remove its document, then run: "
                + "rl drg status");
        }
        if (audit is { ErrorCount: > 0 })
        {
            warnings.Add(
                $"The active profile has {audit.ErrorCount} error(s); run: rl drg mods lint");
        }
        else if (audit is { WarningCount: > 0 })
        {
            warnings.Add(
                $"The active profile has {audit.WarningCount} warning(s); run: rl drg mods lint");
        }
        var runtimePath = Layout.RuntimeFile;
        var runtimePresent = runtimePath is { } && File.Exists(runtimePath);
        var runtimeCurrent = runtimePresent
            && integrator.IsCurrentRuntimeFile(runtimePath!, providerSnapshot);
        if (runtimePresent && !runtimeCurrent)
        {
            warnings.Add("A runtime file is present in the game's Win64 folder that this module does not own.");
        }
        if (providerSnapshot.HasProvider && integration.Installed && !runtimePresent)
        {
            warnings.Add("The integration pak is installed without its runtime file.");
        }
        if (Layout.LocalModsDirectory is { } local && Directory.Exists(local)
            && Directory.EnumerateFileSystemEntries(local).Any())
        {
            warnings.Add(
                "FSD/Mods contains local test mods. The module does not manage that directory.");
        }
        if (integration.Kind == DrgIntegrationKind.Foreign)
            warnings.Add(integration.Detail ?? "The installed pak is not managed by Rook.");
        else if (integration.Kind == DrgIntegrationKind.Stale)
            warnings.Add(
                "The installed pak is stale for the active profile, mod set, or game build; "
                + "run: rl drg mods apply --allow-write");
        else if (integration.Kind == DrgIntegrationKind.Invalid)
            warnings.Add(integration.Detail ?? "The installed pak cannot be inspected.");
        var next = DrgNext.Command(
            app, summary, enabled, integration, running, runtimePresent, audit,
            providerAvailable: providerSnapshot.HasProvider);
        return new DrgStatus(
            Environment is not null,
            Environment?.Root,
            Environment?.ClientState ?? SteamClientState.NotRunning("Steam was not found."),
            Environment?.Session ?? SteamSessionState.Unknown("Steam was not found."),
            Environment?.Ownership ?? SteamOwnershipState.Unknown,
            Discovery,
            app,
            summary,
            enabled,
            running,
            integration,
            runtimePresent,
            runtimeCurrent,
            next,
            warnings,
            audit,
            launch)
        {
            Provider = providerSnapshot,
        };
    }

    /// <summary>The Steam app's install and the required main pak.</summary>
    public DrgAppState AppState()
    {
        var app = Environment?.FindApp(DrgSteam.AppId);
        var install = string.IsNullOrWhiteSpace(app?.InstallDirectory)
            ? Layout.GameDirectory
            : app.InstallDirectory;
        var mainPak = string.IsNullOrWhiteSpace(install)
            ? Layout.MainPak
            : Path.Combine(install, DrgSteam.MainPak);
        var executable = string.IsNullOrWhiteSpace(install)
            ? Layout.Executable
            : Path.Combine(install, DrgSteam.Executable);
        var mainPakPresent = mainPak is not null && File.Exists(mainPak);
        var installed = app is not null
            ? app.FullyInstalled
                && !string.IsNullOrWhiteSpace(install)
                && Directory.Exists(install)
            : !string.IsNullOrWhiteSpace(Layout.GameDirectory)
                && mainPakPresent;
        return new DrgAppState(
            installed,
            install,
            executable,
            mainPak,
            mainPakPresent,
            installed ? (OperatingSystem.IsWindows() ? "windows" : "proton") : "unknown",
            app?.InstallState ?? (Environment is null
                ? SteamInstallState.Unavailable
                : SteamInstallState.NotInstalled),
            app?.BuildId,
            app?.LastUpdated,
            app?.StateFlags ?? 0)
        {
            DlcAppIds = app?.DlcAppIds ?? [],
            SharedDepots = app?.SharedDepots ?? [],
        };
    }

    /// <summary>Whether a DRG client is visible to this account.</summary>
    public bool IsRunning() => _isGameRunning();
}
