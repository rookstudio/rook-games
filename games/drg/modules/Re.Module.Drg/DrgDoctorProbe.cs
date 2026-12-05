using Re.Application.Doctor;
using Re.Eco.Drg;

namespace Re.Module.Drg;

/// <summary>Projects the DRG-local doctor into the launcher-wide health report. The probe is
/// read-only: it reads Steam, the profile, paks and the hook log, and never installs or launches.</summary>
internal sealed class DrgDoctorProbe(DrgGame game) : IDoctorProbe
{
    /// <summary>The stable probe id.</summary>
    public string Id => "drg.local";

    /// <summary>DRG is an installed game ecosystem.</summary>
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        var report = await DrgDoctor.InspectAsync(game, ct).ConfigureAwait(false);
        return report.Checks
            .Where(check => check.Status != DrgCheckStatus.Pass)
            .Select(check => new DoctorFinding(
                check.Code,
                check.Status == DrgCheckStatus.Fail
                    ? DoctorSeverity.Error
                    : DoctorSeverity.Warning)
            {
                Message = check.Detail
                    + (check.Fix is null ? string.Empty : " " + check.Fix),
            })
            .ToArray();
    }
}
