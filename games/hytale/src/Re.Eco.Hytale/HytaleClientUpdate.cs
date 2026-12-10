using System.Globalization;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>Hytale's client update capability. The installed version comes from the launcher's
/// marker, the available version from the official manifest or a stored mirror, and apply replaces
/// the official tree with a full archive. It never patches the client and never moves mod content.</summary>
public sealed class HytaleClientUpdate(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors mirrors) : IGameUpdate
{
    /// <inheritdoc />
    public string GameId => HytaleClientLocation.GameId;

    /// <inheritdoc />
    public async Task<GameUpdateCheck> CheckAsync(
        string? instanceId,
        CancellationToken ct = default)
    {
        var install = await HytaleClientLocation.FindAsync(game, installer, instanceId, ct)
            .ConfigureAwait(false)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Hytale is not installed. Run: rl hytale install --allow-download");

        var installed = HytaleClientLocation.InstalledVersion(install);
        var (release, detail) = await AvailableAsync(install, ct).ConfigureAwait(false);
        var available = release.Version;
        var differs = installed is null
            || !string.Equals(installed, available, StringComparison.Ordinal);

        return new GameUpdateCheck(
            GameId,
            install.Instance?.Id,
            installed,
            available,
            differs,
            Mandatory: false,
            Summary(install, installed, available, release.Source, differs))
        {
            Source = release.Source,
            Detail = installed is null
                ? "The installed client has no recorded version; availability compares the "
                    + $"manifest version '{available}' with an unknown install."
                : !HytaleClientLocation.SameShape(installed, available)
                    ? $"The installed label '{installed}' and the {release.Source} version "
                        + $"'{available}' use different formats; they are compared as exact "
                        + "strings, not by build order."
                    : detail,
            Changes =
            [
                "Replaces the client with the full archive the source offers; this is not a "
                    + "differential patch.",
                "UserData stays outside the replaced client tree and is preserved.",
            ],
        };
    }

    /// <inheritdoc />
    public async Task<GameUpdateResult> ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ConfirmationRequired,
                "Updating the Hytale client writes its files; re-run with confirmation.");
        }

        if (!request.AllowDownload)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.DownloadNotAllowed,
                "A Hytale client update downloads a full archive; pass --allow-download.");
        }

        var install = await HytaleClientLocation.FindAsync(game, installer, request.InstanceId, ct)
            .ConfigureAwait(false)
            ?? throw new GameUpdateException(
                GameUpdateErrorCodes.NoInstance,
                "Hytale is not installed. Run: rl hytale install --allow-download");
        if (!install.Owned)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.NotOwned,
                $"The selected tree '{install.GameDirectory}' is not the launcher-managed official "
                + "layout, so the launcher will not replace it. Run: rl hytale install --force "
                + "--allow-download for a launcher-owned tree.");
        }

        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (status.Running)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.GameRunning,
                "Hytale is running; close the client before updating its files.");
        }

        var from = HytaleClientLocation.InstalledVersion(install);
        var stages = new List<string>();
        var gate = new object();
        var installProgress = new InstallProgress(progress, stages, gate);
        HytaleInstallResult result;
        try
        {
            result = await installer.InstallAsync(
                new HytaleInstallRequest(install.Patchline, Force: true),
                signIn =>
                {
                    lock (gate)
                    {
                        stages.Add("sign-in");
                    }

                    progress?.Report(new GameUpdateProgress(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"sign-in: {signIn.VerificationUriComplete} (code {signIn.UserCode})")));
                    return Task.CompletedTask;
                },
                installProgress,
                ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            throw new GameUpdateException(GameUpdateErrorCodes.ApplyFailed, exception.Message);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            throw new GameUpdateException(
                GameUpdateErrorCodes.ApplyFailed,
                $"The Hytale client update failed: {exception.Message}");
        }

        var steps = new List<string> { "resolved" };
        lock (gate)
        {
            if (stages.Contains("sign-in"))
                steps.Add("signed-in");
            steps.Add(stages.Contains("cached") ? "cached" : "downloaded");
        }

        steps.Add("extracted");
        steps.Add("promoted");
        steps.Add("recorded");
        var updated = !string.Equals(from, result.Version, StringComparison.Ordinal);
        return new GameUpdateResult(
            GameId,
            install.Instance?.Id,
            updated,
            from,
            result.Version,
            updated
                ? $"Updated the Hytale {install.Patchline} client from {from ?? "an unknown build"} "
                    + $"to {result.Version}."
                : $"The Hytale {install.Patchline} client is already {result.Version}; the archive "
                    + "was reinstalled.")
        {
            Steps = steps,
            Warnings =
            [
                "The client is replaced as a full archive; Hytale does not publish a "
                    + "differential patch through this path.",
                "UserData is outside the replaced tree and is preserved.",
            ],
        };
    }

    private async Task<(HytaleClientRelease Release, string? Detail)> AvailableAsync(
        HytaleClientInstall install,
        CancellationToken ct)
    {
        var failures = new List<string>();
        try
        {
            var official = await installer.ResolveLatestAsync(install.Patchline, ct)
                .ConfigureAwait(false);
            return (official, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (HytaleException exception)
        {
            failures.Add(exception.Message);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException)
        {
            failures.Add($"The official Hytale source was unreachable: {exception.Message}");
        }

        IReadOnlyList<HytaleMirror> stored;
        try
        {
            stored = await mirrors.ListAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            stored = [];
            failures.Add($"Stored mirrors could not be read: {exception.Message}");
        }

        foreach (var mirror in stored)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var release = await installer.ResolveLatestAsync(
                    mirror,
                    install.Patchline,
                    version: null,
                    ct).ConfigureAwait(false);
                return (release,
                    $"The official source did not answer; the available version came from the "
                    + $"stored mirror '{mirror.Name}'.");
            }
            catch (HytaleException exception)
            {
                failures.Add($"Mirror '{mirror.Name}': {exception.Message}");
            }
            catch (Exception exception) when (
                exception is HttpRequestException or IOException)
            {
                failures.Add($"Mirror '{mirror.Name}' was unreachable: {exception.Message}");
            }
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.CheckFailed,
            "Could not check the Hytale client version. "
            + string.Join(" ", failures)
            + " Run: rl hytale install --allow-download to sign in, or configure a mirror with "
            + "rl hytale mirror add.");
    }

    private static string Summary(
        HytaleClientInstall install,
        string? installed,
        string available,
        string source,
        bool differs) =>
        differs
            ? $"Hytale {install.Patchline}: installed {installed ?? "unknown"}, {source} offers "
                + $"{available}."
            : $"Hytale {install.Patchline}: client {installed} is current for {source}.";

    private sealed class InstallProgress(
        IProgress<GameUpdateProgress>? progress,
        List<string> stages,
        object gate) : IProgress<HytaleInstallProgress>
    {
        public void Report(HytaleInstallProgress value)
        {
            lock (gate)
            {
                if (value.Stage is "cached" or "sign-in")
                    stages.Add(value.Stage);
            }

            progress?.Report(new GameUpdateProgress(
                value.Stage,
                (int)Math.Min(value.CompletedBytes, int.MaxValue),
                (int)Math.Min(value.TotalBytes, int.MaxValue),
                value.TotalBytes > 0 ? (double)value.CompletedBytes / value.TotalBytes : null,
                value.CompletedBytes));
        }
    }
}
