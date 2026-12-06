using Re.Application;
using Re.Application.Operations;
using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>Background preparation for a GUI: resolve a server and ensure its engine/content in
/// the daemon, streaming progress through the platform's operation sink. Launch stays a foreground
/// command because it needs the account's one-operation secret material.</summary>
internal static class SS14Daemon
{
    public static async Task<SubmitResolution> InstallAsync(
        SS14Game game,
        DaemonRequest request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Target))
            return SubmitResolution.Refuse("an SS14 install submit needs a server address or bundle path");
        if (!SS14Uris.TryParse(request.Target, out var address))
        {
            return SubmitResolution.Refuse(
                $"'{request.Target}' is not an ss14:// or ss14s:// address");
        }
        // The operation downloads an engine and content. A submit without a source grant has not
        // consented to that, so refuse before resolving the server or touching the network.
        if (string.IsNullOrWhiteSpace(request.AllowSources))
        {
            return SubmitResolution.Refuse(
                "an SS14 install needs --allow-sources (for example 'all') to download the server's "
                + "engine and content");
        }
        SS14ServerInfo info;
        try
        {
            info = await game.ResolveServerAsync(address.Value, ct: ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is SS14Exception or HttpRequestException)
        {
            return SubmitResolution.Refuse(exception.Message);
        }
        var name = string.IsNullOrWhiteSpace(info.Name) ? address.Value : info.Name;
        var operationId = $"ss14.install:{address.Value}:{Guid.NewGuid():n}";
        return SubmitResolution.Accept(new SubmitSpec(
            operationId,
            "Prepare " + name,
            async (progress, token) =>
            {
                try
                {
                    var result = await game.EnsureServerEnvironmentAsync(
                        info,
                        allowDownload: true,
                        new ProgressAdapter(progress),
                        token).ConfigureAwait(false);
                    return new OperationTerminal(
                        OperationStatus.Succeeded,
                        $"engine {result.EngineVersion}; content {result.ContentVersion}");
                }
                catch (OperationCanceledException)
                {
                    return new OperationTerminal(OperationStatus.Canceled);
                }
                catch (Exception exception)
                {
                    return new OperationTerminal(OperationStatus.Failed, exception.Message);
                }
            }));
    }

    private sealed class ProgressAdapter(IProgress<OperationProgress> sink) : IProgress<SS14Progress>
    {
        public void Report(SS14Progress value) => sink.Report(new OperationProgress(
            "ss14",
            OperationStatus.Running,
            value.Stage,
            value.Stage,
            value.Fraction ?? 0,
            0,
            0,
            value.Completed,
            value.Total ?? 0,
            value.Detail,
            value.Detail));
    }
}
