using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>First-run facts read only from local install, configuration and mod files. The report
/// never fetches metadata, never launches the game and never writes.</summary>
internal sealed class RimWorldReadiness(RimWorldWorkspace workspace) : IEcosystemReadiness
{
    internal const string EcosystemId = "eco:rimworld";

    /// <inheritdoc />
    public string Id => EcosystemId;

    /// <inheritdoc />
    public string DisplayName => "RimWorld";

    /// <summary>RimWorld has a mod surface, the launcher points at the install, and the launcher
    /// starts the native process. It contributes no platform instances and consumes no accounts.</summary>
    internal static readonly LauncherGameCapabilities Capabilities = new()
    {
        HasMods = true,
        ManagesInstall = true,
        ManagesLaunch = true,
        ContributesInstances = false,
        UsesAccounts = false,
    };

    /// <inheritdoc />
    public Task<EcosystemReadinessReport> InspectAsync(CancellationToken ct = default)
    {
        var status = workspace.Status();
        var steps = new List<ReadinessStep>
        {
            new(
                "Game directory found",
                status.Found,
                status.Found ? null : "rl rimworld setup --game-dir <path>"),
            new(
                "ModsConfig.xml ready",
                status.ModsConfigPresent,
                status.ModsConfigPresent ? null : "rl rimworld mods sort --apply"),
            new(
                "Ready to play",
                status.Found && !status.GameRunning,
                status.GameRunning ? "Close RimWorld" : "rl rimworld play --allow-launch"),
        };
        var summary = !status.Found
            ? "RimWorld was not found locally. Point the launcher at a GOG or direct install."
            : status.GameRunning
                ? $"{status.ModCount} mods installed, {status.ActiveCount} active; RimWorld is running"
                : $"{status.ModCount} mods installed, {status.ActiveCount} active; "
                    + $"game {status.GameVersion ?? "version unknown"}";
        return Task.FromResult(new EcosystemReadinessReport(
            Id,
            DisplayName,
            status.Found,
            summary,
            steps,
            status.Next)
        {
            Capabilities = Capabilities,
            InstallState = status.Found
                ? LauncherGameInstallState.Installed
                : LauncherGameInstallState.NotInstalled,
            InstallDetail = status.Found
                ? $"{status.InstallSource}: {status.GameDir}"
                : status.Detail,
        });
    }
}
