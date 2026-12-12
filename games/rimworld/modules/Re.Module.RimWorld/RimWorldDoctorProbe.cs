using Re.Application.Doctor;
using Re.Eco.RimWorld;

namespace Re.Module.RimWorld;

/// <summary>Read-only RimWorld diagnostics. The probe reads the install, the mod catalog, the
/// Steam manifest and the recorded Workshop items; it never starts Steam, walks Workshop content
/// or writes ModsConfig.xml.</summary>
internal sealed class RimWorldDoctorProbe(RimWorldWorkspace workspace) : IDoctorProbe
{
    internal const string GameMissing = "rimworld.game-missing";
    internal const string SteamMissing = "rimworld.steam-missing";
    internal const string ModsConfigMissing = "rimworld.mods-config-missing";
    internal const string WorkshopUpdates = "rimworld.workshop-updates";
    internal const string WorkshopContentMissing = "rimworld.workshop-content-missing";
    internal const string DlcIssue = "rimworld.dlc-issue";

    /// <inheritdoc />
    public string Id => "rimworld.local";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var status = workspace.Status();
        var findings = new List<DoctorFinding>();
        if (!status.Found)
        {
            findings.Add(new DoctorFinding(
                GameMissing, DoctorSeverity.Warning, "setup-rimworld")
            {
                Message = status.Detail
                    ?? "RimWorld was not found. Point the launcher at a GOG or direct install.",
            });
        }

        if (!status.SteamFound)
        {
            findings.Add(new DoctorFinding(
                SteamMissing, DoctorSeverity.Information, "install-steam")
            {
                Message = "Steam was not found; GOG and direct installs still work, but Steam "
                    + "DLC and Workshop evidence cannot be read.",
            });
        }

        if (!status.ModsConfigPresent)
        {
            findings.Add(new DoctorFinding(
                ModsConfigMissing, DoctorSeverity.Information, "run-rimworld-mods-sort")
            {
                Message = "ModsConfig.xml is missing; a sort or first launch creates it.",
            });
        }

        foreach (var group in status.SortDiagnostics
            .GroupBy(diagnostic => diagnostic.Code, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var severity = group.Any(item => item.Severity == "error")
                ? DoctorSeverity.Error
                : group.Any(item => item.Severity == "warning")
                    ? DoctorSeverity.Warning
                    : DoctorSeverity.Information;
            var messages = group
                .Select(item => item.Message)
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .Distinct(StringComparer.Ordinal)
                .Take(3)
                .ToArray();
            findings.Add(new DoctorFinding(
                group.Key.StartsWith("dlc-", StringComparison.Ordinal)
                    ? DlcIssue
                    : "rimworld." + group.Key,
                severity,
                RemediationFor(group.Key))
            {
                Message = messages.Length == 0 ? group.Key : string.Join("; ", messages),
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["count"] = group.Count().ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                },
            });
        }

        if (status.SteamFound && status.Found)
        {
            if (status.OutdatedWorkshopItems > 0)
            {
                findings.Add(new DoctorFinding(
                    WorkshopUpdates, DoctorSeverity.Information,
                    "run-rimworld-mods-update")
                {
                    Message = $"{status.OutdatedWorkshopItems} recorded Workshop item(s) were "
                        + "republished since they were installed.",
                });
            }

            var report = workspace.Workshop.Outdated();
            foreach (var warning in report.Warnings)
            {
                findings.Add(new DoctorFinding(
                    WorkshopContentMissing, DoctorSeverity.Warning,
                    "reinstall-rimworld-workshop-content")
                {
                    Message = warning,
                });
            }
        }

        return Task.FromResult<IReadOnlyList<DoctorFinding>>(findings);
    }

    private static string RemediationFor(string code) => code switch
    {
        RimWorldDiagnosticCodes.DlcContentMissing
            or RimWorldDiagnosticCodes.DlcManifestMismatch
            or RimWorldDiagnosticCodes.DlcUnknownApp => "check-rimworld-dlc",
        RimWorldDiagnosticCodes.UnreadableModsConfig => "repair-rimworld-mods-config",
        RimWorldDiagnosticCodes.MissingActiveMod
            or RimWorldDiagnosticCodes.MissingDependency
            or RimWorldDiagnosticCodes.Cycle
            or RimWorldDiagnosticCodes.Incompatible => "run-rimworld-mods-validate",
        RimWorldDiagnosticCodes.DuplicatePackageId => "remove-rimworld-duplicate-mod",
        _ => "run-rimworld-mods-validate",
    };
}
