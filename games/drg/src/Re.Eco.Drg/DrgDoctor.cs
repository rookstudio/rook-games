using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>How one doctor check ended.</summary>
public enum DrgCheckStatus
{
    /// <summary>The check passed.</summary>
    Pass,

    /// <summary>The launcher can continue, but the user should look at this.</summary>
    Warning,

    /// <summary>A launch or apply would be unsafe until this is fixed.</summary>
    Fail,
}

/// <summary>One local, read-only doctor finding with a stable token.</summary>
public sealed record DrgCheck(
    string Code,
    string Label,
    DrgCheckStatus Status,
    string Detail,
    string? Fix = null);

/// <summary>The complete local health report for DRG.</summary>
public sealed record DrgDoctorReport(
    bool Healthy,
    IReadOnlyList<DrgCheck> Checks,
    DrgStatus Status,
    DrgAuditReport? Audit,
    SteamLaunchConfiguration? Launch)
{
    /// <summary>Failures, warnings and the total count.</summary>
    public int Failures => Checks.Count(check => check.Status == DrgCheckStatus.Fail);

    /// <summary>The number of non-fatal findings.</summary>
    public int Warnings => Checks.Count(check => check.Status == DrgCheckStatus.Warning);

    /// <summary>The first failure, for a compact status line.</summary>
    public DrgCheck? FirstFailure => Checks.FirstOrDefault(
        check => check.Status == DrgCheckStatus.Fail);
}

/// <summary>Checks every local seam a DRG launch depends on: Steam discovery, the install, the
/// active profile, pak readability, the bundled hook, the hook's log, and Steam's own launch
/// options. It never downloads, installs, or launches anything.</summary>
public static class DrgDoctor
{
    /// <summary>Inspects the installed game and the active profile.</summary>
    public static async Task<DrgDoctorReport> InspectAsync(
        DrgGame game,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var checks = new List<DrgCheck>();
        var app = status.App;
        checks.Add(Check(
            "drg.steam",
            "Steam discovery",
            status.SteamFound,
            status.SteamFound ? status.SteamRoot ?? "found" : "Steam was not found.",
            "Install Steam or set RL_STEAM_ROOT."));
        checks.Add(Check(
            "drg.game",
            "Game install",
            app.Installed,
            app.Installed ? app.InstallDirectory ?? "installed" : "Deep Rock Galactic is not installed.",
            "Install it through Steam, then retry: rl drg status"));
        checks.Add(Check(
            "drg.main-pak",
            "Main pak",
            app.MainPakPresent,
            app.MainPak ?? "missing",
            "Verify the Steam files, then retry: rl drg status"));
        var missingShared = app.SharedDepots
            .Where(depot => game.Environment?.FindApp(depot.AppId) is null)
            .ToArray();
        checks.Add(new DrgCheck(
            "drg.shared-depots",
            "Steam shared depots",
            missingShared.Length == 0 ? DrgCheckStatus.Pass : DrgCheckStatus.Warning,
            missingShared.Length == 0
                ? $"{app.SharedDepots.Count} shared depot(s) recorded."
                : "Shared depot(s) name an app with no local manifest: "
                    + string.Join(", ", missingShared.Select(depot =>
                        $"{depot.DepotId} -> {depot.AppId}")),
            missingShared.Length == 0
                ? null
                : "Verify the game files in Steam, then run: rl drg doctor"));
        checks.Add(Check(
            "drg.profile",
            "Active profile",
            status.ActiveProfile is { Readable: true },
            status.ActiveProfile switch
            {
                null => "No active profile.",
                { Readable: true } profile => $"{profile.Name} · {profile.Enabled}/{profile.Mods} enabled",
                { } profile => $"Profile '{profile.Name}' cannot be read.",
            },
            status.ActiveProfile is null
                ? "rl drg profiles use default --yes"
                : "Repair the profile document, or delete that profile and create a new one."));

        var audit = status.Audit;
        var auditErrors = audit?.Issues
            .Where(issue => issue.Severity == DrgIssueSeverity.Error)
            .ToArray() ?? [];
        var auditReadable = status.ActiveProfile is not { Readable: false };
        checks.Add(Check(
            "drg.profile-audit",
            "Profile audit",
            auditReadable && auditErrors.Length == 0,
            !auditReadable
                ? $"Profile '{status.ActiveProfile!.Name}' cannot be read."
                : audit is null
                    ? "No profile to audit."
                    : auditErrors.Length == 0
                        ? $"{audit.WarningCount} warning(s), {audit.InfoCount} note(s)."
                        : string.Join("; ", auditErrors.Select(issue => issue.Message)),
            "rl drg mods lint"));

        checks.Add(Check(
            "drg.library",
            "Mod library",
            audit is null || !audit.Issues.Any(issue =>
                issue.Code is "drg-library-missing" or "drg-library-corrupt"),
            audit is null
                ? "No profile."
                : $"{audit.Mods.Count(mod => mod.Entries > 0)} readable mod(s). "
                    + "Re-add a corrupt mod from its source to replace the blob.",
            "rl drg mods verify"));
        checks.Add(IntegrationCheck(status));
        checks.Add(HookCheck(status));
        checks.Add(HookLogCheck(status, game.Layout));

        var launch = status.Launch
            ?? (status.SteamRoot is { Length: > 0 } root
                ? SteamLaunchConfigurationProbe.Inspect(
                    root, DrgSteam.AppId, game.Environment?.Libraries)
                : null);
        checks.Add(LaunchOptionCheck(status, launch));
        checks.Add(new DrgCheck(
            "drg.game-running",
            "Game process",
            status.Running ? DrgCheckStatus.Warning : DrgCheckStatus.Pass,
            status.Running ? "Deep Rock Galactic is running." : "No DRG process is visible.",
            status.Running ? "Close the game before changing mods." : null));

        return new DrgDoctorReport(
            checks.All(check => check.Status != DrgCheckStatus.Fail),
            checks,
            status,
            audit,
            launch);
    }

    private static DrgCheck Check(
        string code,
        string label,
        bool passed,
        string detail,
        string? fix = null,
        DrgCheckStatus failure = DrgCheckStatus.Fail) =>
        new(code, label, passed ? DrgCheckStatus.Pass : failure, detail, passed ? null : fix);

    private static DrgCheck IntegrationCheck(DrgStatus status) => status.Integration.Kind switch
    {
        DrgIntegrationKind.Current => new(
            "drg.integration", "Integration", DrgCheckStatus.Pass,
            "mods_P.pak matches the active profile and game build."),
        DrgIntegrationKind.None => new(
            "drg.integration", "Integration", DrgCheckStatus.Pass,
            "No integration pak is installed."),
        DrgIntegrationKind.Stale => new(
            "drg.integration", "Integration", DrgCheckStatus.Warning,
            status.Integration.Detail ?? "The installed pak is stale.",
            "rl drg mods apply --allow-write"),
        DrgIntegrationKind.Foreign => new(
            "drg.integration", "Integration", DrgCheckStatus.Warning,
            status.Integration.Detail ?? "A foreign pak is installed.",
            "rl drg mods apply --allow-write --force"),
        _ => new(
            "drg.integration", "Integration", DrgCheckStatus.Fail,
            status.Integration.Detail ?? "The installed pak cannot be inspected.",
            "rl drg mods apply --allow-write --force"),
    };

    private static DrgCheck HookCheck(DrgStatus status)
    {
        if (!status.Integration.Installed && !status.MintHookPresent)
            return new("drg.hook", "Mint hook", DrgCheckStatus.Pass, "Not needed; no integration is installed.");
        if (!status.MintHookPresent)
            return new(
                "drg.hook", "Mint hook", DrgCheckStatus.Fail,
                "The integration pak is installed without its hook.",
                "rl drg mods apply --allow-write");
        return status.MintHookBundled
            ? new("drg.hook", "Mint hook", DrgCheckStatus.Pass, "Rook's bundled Mint hook is present.")
            : new(
                "drg.hook", "Mint hook", DrgCheckStatus.Warning,
                "A foreign Mint hook is present in FSD/Binaries/Win64.",
                "rl drg mods apply --allow-write --force");
    }

    private static DrgCheck HookLogCheck(DrgStatus status, DrgLayout layout)
    {
        var log = DrgHookLog.Inspect(layout.MintHookLog, status.Integration.Installed);
        return new DrgCheck(
            "drg.hook-log", "Hook log", log.Status, log.Detail, log.Fix);
    }

    private static DrgCheck LaunchOptionCheck(
        DrgStatus status,
        SteamLaunchConfiguration? launch)
    {
        if (!status.Integration.Installed)
            return new(
                "drg.launch-options", "Steam launch options", DrgCheckStatus.Pass,
                launch?.Detail ?? "No integration is installed.");
        var options = launch?.LaunchOptions ?? string.Empty;
        if (options.Contains("-disablemodding", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                "drg.launch-options", "Steam launch options", DrgCheckStatus.Pass,
                "Steam carries -disablemodding.");
        }
        return new(
            "drg.launch-options", "Steam launch options", DrgCheckStatus.Warning,
            "Steam does not carry -disablemodding; launching from Steam directly will open the "
            + "built-in modding UI. Launch through: rl drg play --allow-launch",
            "Use rl drg play, or add -disablemodding in Steam's launch options yourself.");
    }

    private static string Trim(string value) =>
        value.Length <= 160 ? value : value[..157] + "…";
}
