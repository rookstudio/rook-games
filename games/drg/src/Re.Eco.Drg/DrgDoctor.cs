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
/// active profile, pak readability, the external runtime file, and Steam's own launch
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
        checks.Add(RuntimeFileCheck(status, game.HasIntegrationProvider));

        var launch = status.Launch
            ?? (status.SteamRoot is { Length: > 0 } root
                ? SteamLaunchConfigurationProbe.Inspect(
                    root, DrgSteam.AppId, game.Environment?.Libraries)
                : null);
        checks.Add(LaunchOptionCheck(launch));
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

    private static DrgCheck RuntimeFileCheck(DrgStatus status, bool providerAvailable)
    {
        if (!providerAvailable)
        {
            return status.RuntimeFilePresent
                ? new(
                    "drg.runtime-file", "Runtime file", DrgCheckStatus.Warning,
                    "A runtime file is present in FSD/Binaries/Win64; this module does not manage it.",
                    "Review or remove the file outside Rook.")
                : new(
                    "drg.runtime-file", "Runtime file", DrgCheckStatus.Pass,
                    "Not needed; this module does not install a runtime file.");
        }
        if (!status.Integration.Installed && !status.RuntimeFilePresent)
            return new("drg.runtime-file", "Runtime file", DrgCheckStatus.Pass, "Not needed; no integration is installed.");
        if (!status.RuntimeFilePresent)
            return new(
                "drg.runtime-file", "Runtime file", DrgCheckStatus.Fail,
                "The integration pak is installed without its runtime file.",
                "rl drg mods apply --allow-write");
        return status.RuntimeFileCurrent
            ? new("drg.runtime-file", "Runtime file", DrgCheckStatus.Pass, "The installed runtime file is current.")
            : new(
                "drg.runtime-file", "Runtime file", DrgCheckStatus.Warning,
                "A different runtime file is present in FSD/Binaries/Win64.",
                "Review or remove the file outside Rook.");
    }

    private static DrgCheck LaunchOptionCheck(SteamLaunchConfiguration? launch) =>
        new(
            "drg.launch-options",
            "Steam launch options",
            DrgCheckStatus.Pass,
            launch?.Detail ?? "Steam uses its own launch options.");

    private static string Trim(string value) =>
        value.Length <= 160 ? value : value[..157] + "…";
}
