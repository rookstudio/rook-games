using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>Pure local diagnostics for the SS14 module. Nothing here contacts a hub, downloads a
/// file or starts an engine; every finding names evidence the operator can inspect.</summary>
internal static class SS14Doctor
{
    public static async Task<SS14DoctorView> InspectAsync(
        SS14Game game, CancellationToken ct = default)
    {
        var findings = new List<string>();
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (!status.AccountsAvailable)
            findings.Add("The launcher account module is not installed; SS14 sign-in is unavailable.");
        else if (status.Account is null)
            findings.Add("No SS14 account is selected.");
        if (status.Engines.Count == 0)
            findings.Add("No Robust engine is installed.");
        foreach (var engine in status.Engines.Where(engine => !engine.Present))
            findings.Add($"Engine {engine.Version} has a sidecar but its archive is missing.");
        if (status.Versions.Count == 0)
            findings.Add("No server content is cached.");
        var verify = await game.Content.VerifyAsync(deep: false, ct).ConfigureAwait(false);
        if (!verify.Healthy)
            findings.Add("The content database failed integrity checks: "
                + string.Join("; ", verify.Problems));
        if (status.State.Hubs.Count == 0)
            findings.Add("No user hub is configured; the official hub is still available.");
        var stale = await game.Content.PruneRunningClientsAsync(ct).ConfigureAwait(false);
        if (stale > 0)
            findings.Add($"{stale} stale running-client record(s) were pruned.");
        if (string.IsNullOrWhiteSpace(status.State.LastServerAddress))
            findings.Add("No server is selected yet.");
        var healthy = !findings.Any(finding =>
            finding.Contains("failed", StringComparison.OrdinalIgnoreCase)
            || finding.Contains("missing", StringComparison.OrdinalIgnoreCase));
        return new SS14DoctorView(healthy, findings, status.Next);
    }
}
