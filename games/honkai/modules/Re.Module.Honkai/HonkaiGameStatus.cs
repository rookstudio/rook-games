using Re.Eco.Honkai;

namespace Re.Module.Honkai;

/// <summary>The single Honkai Impact 3rd contribution. It carries the status read and the game's
/// install-update and integrity capabilities on one identity, so the platform discovers both from
/// the same registration. No method here fetches in a status read.</summary>
internal sealed class HonkaiGameStatus(
    HonkaiDiscovery discovery,
    HonkaiClientUpdate update,
    HonkaiClientVerify verify,
    IHonkaiPlatform platform)
    : IGameStatus, IGameUpdate, IGameVerify
{
    internal const string EcosystemId = HonkaiIdentity.EcosystemId;

    internal const string SetupCommand = "rl honkai setup --game-dir <install-root>";
    internal const string PlayCommand = "rl honkai play --allow-launch";
    internal const string VerifyCommand = "rl game verify --game eco:honkai";

    private static readonly GameCapabilities Capabilities = new()
    {
        ManagesLaunch = true,
        ExternalStore = "hoyoplay",
    };

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => HonkaiIdentity.DisplayName;

    /// <inheritdoc />
    string IGameUpdate.GameId => EcosystemId;

    /// <inheritdoc />
    string IGameVerify.GameId => EcosystemId;

    /// <inheritdoc />
    public async Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        var result = await discovery.DiscoverAsync(ct).ConfigureAwait(false);
        var install = result.Install;
        var usable = install is { IsUsable: true };
        var steam = install?.IsSteam == true;
        var version = install?.Version;
        var next = NextCommand(result);
        var summary =
            install is null
                ? "Honkai Impact 3rd was not found; point Rook at the install to enable Play."
                : install.IsSteam && !install.Located
                    ? "Steam owns this install; open Steam to install or update the client."
                    : !usable
                        ? $"The install at '{install.Root}' is incomplete: "
                            + string.Join(" ", install.Problems)
                        : steam
                            ? $"Steam owns the install; local version {version ?? "unknown"}. "
                                + "Rook checks the HYP version and hands launch to Steam."
                            : $"Honkai Impact 3rd {version} is installed; Play checks the mandatory "
                                + "HYP version first.";

        var userData = string.IsNullOrWhiteSpace(platform.LocalAppData)
            ? null
            : HonkaiIdentity.UserDataRoot(platform.LocalAppData);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["branch"] = HonkaiIdentity.SupportedBranchId,
            ["branchBiz"] = HonkaiIdentity.SupportedBranchBiz,
            ["updateCommand"] = HonkaiIdentity.ExternalUpdateCommand,
            ["steam"] = steam ? "yes" : "no",
        };
        if (version is { Length: > 0 })
            facts["version"] = version;
        if (install?.Config?.Channel is { Length: > 0 } channel)
            facts["channel"] = channel;
        if (install?.Config?.SubChannel is { Length: > 0 } subChannel)
            facts["subChannel"] = subChannel;
        if (install?.Config?.Cps is { Length: > 0 } cps)
            facts["cps"] = cps;
        if (result.ExplicitRoot is { Length: > 0 } explicitRoot)
            facts["explicitRoot"] = explicitRoot;
        if (userData is { Length: > 0 })
            facts["userData"] = userData;

        IReadOnlyList<ReadinessStep> steps =
        [
            new("Client located", install is not null,
                install is null ? SetupCommand : null),
            new("Structure valid", usable,
                usable ? null : install is null ? SetupCommand : VerifyCommand),
            new("Version recorded", !string.IsNullOrWhiteSpace(version),
                string.IsNullOrWhiteSpace(version) ? HonkaiIdentity.ExternalUpdateCommand : null),
            new("Ready to play", usable,
                usable ? null : install is null ? SetupCommand : VerifyCommand),
        ];

        return new GameStatus(
            EcosystemId,
            HonkaiIdentity.DisplayName,
            usable,
            summary,
            steps,
            next)
        {
            Capabilities = Capabilities,
            InstallState = install is null
                ? LauncherGameInstallState.NotInstalled
                : install.IsSteam
                    ? usable
                        ? LauncherGameInstallState.Installed
                        : LauncherGameInstallState.Unknown
                    : usable
                        ? LauncherGameInstallState.Installed
                        : LauncherGameInstallState.FilesCorrupt,
            InstallDetail = install?.Root is { Length: > 0 } root
                ? version is { Length: > 0 } ? $"{root} · {version}" : root
                : result.SteamRoot is { Length: > 0 } steamRoot
                    ? $"Steam · {steamRoot}"
                    : null,
            Facts = facts,
        };
    }

    /// <inheritdoc />
    async Task<GameUpdateCheck> IGameUpdate.CheckAsync(
        string? instanceId,
        CancellationToken ct) =>
        await update.CheckAsync(instanceId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        update.ApplyAsync(request, progress, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.VerifyAsync(
        string? instanceId,
        CancellationToken ct) =>
        verify.VerifyAsync(instanceId, ct);

    /// <inheritdoc />
    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct) =>
        verify.RepairAsync(request, progress, ct);

    private static string NextCommand(HonkaiDiscoveryResult result)
    {
        var install = result.Install;
        if (install is null)
            return SetupCommand;
        if (install.IsSteam && !install.Located)
            return HonkaiIdentity.ExternalUpdateCommand;
        if (!install.IsUsable)
            return VerifyCommand;
        return PlayCommand;
    }
}
