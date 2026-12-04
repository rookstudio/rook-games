using Re.Application.Doctor;
using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>Typed SS14 findings for the platform doctor. The probe reads local state only and
/// reports stable codes; the dedicated <c>rl ss14 doctor</c> adds human evidence.</summary>
internal sealed class SS14DoctorProbe(SS14Game game) : IDoctorProbe
{
    /// <summary>No SS14 account is selected.</summary>
    public const string AccountMissing = "ss14.account-missing";
    /// <summary>No Robust engine is installed.</summary>
    public const string EngineMissing = "ss14.engine-missing";
    /// <summary>An engine sidecar points at a missing archive.</summary>
    public const string EngineCorrupt = "ss14.engine-corrupt";
    /// <summary>No content is cached.</summary>
    public const string ContentMissing = "ss14.content-missing";
    /// <summary>The content database failed its integrity check.</summary>
    public const string ContentCorrupt = "ss14.content-corrupt";
    /// <summary>No server is selected.</summary>
    public const string ServerMissing = "ss14.server-missing";

    public string Id => "ss14";
    public DoctorArea Area => DoctorArea.Ecosystem;

    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        SS14LocalStatus status;
        try
        {
            status = await game.StatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [new DoctorFinding(DoctorCodes.ProbeFailed, DoctorSeverity.Error)];
        }

        var findings = new List<DoctorFinding>();
        if (!status.AccountsAvailable || status.Account is null)
        {
            findings.Add(new DoctorFinding(
                AccountMissing,
                status.AccountsAvailable ? DoctorSeverity.Warning : DoctorSeverity.Error,
                "rl-ss14-account-add"));
        }
        if (status.Engines.Count == 0)
        {
            findings.Add(new DoctorFinding(
                EngineMissing, DoctorSeverity.Warning, "rl-ss14-play"));
        }
        foreach (var engine in status.Engines.Where(engine => !engine.Present))
        {
            findings.Add(new DoctorFinding(
                EngineCorrupt,
                DoctorSeverity.Error,
                "rl-ss14-engine-install")
            {
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["version"] = engine.Version,
                    ["path"] = engine.Path,
                },
            });
        }
        if (status.Versions.Count == 0)
        {
            findings.Add(new DoctorFinding(
                ContentMissing, DoctorSeverity.Information, "rl-ss14-play"));
        }
        var verify = await game.Content.VerifyAsync(deep: false, ct).ConfigureAwait(false);
        if (!verify.Healthy)
        {
            findings.Add(new DoctorFinding(
                ContentCorrupt,
                DoctorSeverity.Error,
                "rl-ss14-content-verify")
            {
                Message = string.Join("; ", verify.Problems),
            });
        }
        if (string.IsNullOrWhiteSpace(status.State.LastServerAddress))
        {
            findings.Add(new DoctorFinding(
                ServerMissing, DoctorSeverity.Information, "rl-ss14-servers"));
        }
        return findings;
    }
}
