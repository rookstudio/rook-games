using System.Globalization;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>Hytale's client update capability. The installed version comes from the launcher's
/// marker, the available version from the official manifest or a stored mirror, and apply replaces
/// the official tree with a full archive. It never patches the client and never moves mod content.
/// An explicit <see cref="GameUpdateRequest.Version"/> is installed only when a configured source
/// can serve that exact version; otherwise the request is refused with
/// <c>game-update.version-unsupported</c>.</summary>
public sealed class HytaleClientUpdate(
    HytaleGame game,
    HytaleInstaller installer,
    HytaleMirrors mirrors) : IGameUpdate
{
    /// <summary>Why this path always installs a full archive. The statement is factual and names
    /// the endpoint and the missing input; it is shown as a result warning.</summary>
    public const string DifferentialNotImplemented =
        "Hytale differential updates are not implemented. The official patch endpoint "
        + "(https://account-data.hytale.com/patches/{os}/{arch}/{branch}/{fromBuild}) returns "
        + "wharf .pwr patches that must be applied over the installed numeric build, while the "
        + "launcher marker records only the display version. This update installed a full archive.";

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
        var (release, _, detail) = await ResolveAsync(install, null, ct).ConfigureAwait(false);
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

        // A null Version keeps the historic behaviour: the official device-code install signs in
        // and resolves the current build itself. A requested version is only reachable when a
        // configured source lists it, so it is resolved here or refused before any write.
        HytaleClientRelease? release = null;
        HytaleMirror? mirror = null;
        if (request.Version is not null)
        {
            (release, mirror, _) = await ResolveAsync(install, request.Version, ct)
                .ConfigureAwait(false);
        }

        var from = HytaleClientLocation.InstalledVersion(install);
        var stages = new List<string>();
        var gate = new object();
        var installProgress = new InstallProgress(progress, stages, gate);
        HytaleInstallResult result;
        try
        {
            result = mirror is null
                ? await installer.InstallAsync(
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
                                $"sign-in: {signIn.VerificationUriComplete} "
                                    + $"(code {signIn.UserCode})")));
                        return Task.CompletedTask;
                    },
                    installProgress,
                    ct).ConfigureAwait(false)
                : await installer.InstallFromMirrorAsync(
                    mirror,
                    install.Patchline,
                    release!.Version,
                    force: true,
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
        var cached = false;
        lock (gate)
        {
            if (stages.Contains("sign-in"))
                steps.Add("signed-in");
            cached = stages.Contains("cached");
        }

        steps.Add(cached ? "cached" : "downloaded");
        steps.Add(mirror is null || LooksLikeZip(result.ArchivePath)
            ? "extracted"
            : "butler-applied");
        steps.Add("promoted");
        steps.Add("recorded");
        steps.Add("full-archive");

        var updated = !string.Equals(from, result.Version, StringComparison.Ordinal);
        var source = mirror is null ? "official" : $"mirror '{mirror.Name}'";
        var warnings = new List<string> { DifferentialNotImplemented };
        if (request.Version is { Length: > 0 } requested
            && !string.Equals(requested, result.Version, StringComparison.Ordinal))
        {
            warnings.Add(
                $"The official source published {result.Version} after the requested version "
                + $"{requested} was resolved; the tree now holds {result.Version}.");
        }

        warnings.Add("UserData is outside the replaced tree and is preserved.");
        return new GameUpdateResult(
            GameId,
            install.Instance?.Id,
            updated,
            from,
            result.Version,
            updated
                ? $"Updated the Hytale {install.Patchline} client from {from ?? "an unknown build"} "
                    + $"to {result.Version} from the {source}."
                : $"The Hytale {install.Patchline} client is already {result.Version}; the archive "
                    + $"from the {source} was reinstalled.")
        {
            Steps = steps,
            Warnings = warnings,
        };
    }

    private async Task<(HytaleClientRelease Release, HytaleMirror? Mirror, string? Detail)>
        ResolveAsync(
            HytaleClientInstall install,
            string? requested,
            CancellationToken ct)
    {
        var failures = new List<string>();
        HytaleClientRelease? official = null;
        try
        {
            official = await installer.ResolveLatestAsync(install.Patchline, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HytaleException or HttpRequestException or IOException)
        {
            failures.Add(exception.Message);
        }

        if (official is not null
            && (requested is null || Same(requested, official.Version)))
        {
            return (official, null, null);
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
                if (requested is null)
                {
                    var latest = await installer.ResolveLatestAsync(
                        mirror,
                        install.Patchline,
                        version: null,
                        ct).ConfigureAwait(false);
                    return (latest, mirror,
                        $"The official source did not answer; the available version came from the "
                        + $"stored mirror '{mirror.Name}'.");
                }

                var versions = await installer.ListMirrorVersionsAsync(
                    mirror, install.Patchline, ct).ConfigureAwait(false);
                if (!versions.Any(version => Same(version, requested)))
                {
                    failures.Add(
                        $"Mirror '{mirror.Name}' does not list version '{requested}'.");
                    continue;
                }

                var release = await installer.ResolveLatestAsync(
                    mirror,
                    install.Patchline,
                    requested,
                    ct).ConfigureAwait(false);
                return (release, mirror, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is HytaleException or HttpRequestException or IOException)
            {
                failures.Add($"Mirror '{mirror.Name}': {exception.Message}");
            }
        }

        if (requested is not null)
        {
            var known = official is null
                ? "no configured source lists it"
                : $"the official source offers {official.Version}";
            throw new GameUpdateException(
                GameUpdateErrorCodes.VersionUnsupported,
                $"Hytale {install.Patchline} cannot install version '{requested}': {known}. "
                + "Run: rl game versions list --game eco:hytale");
        }

        throw new GameUpdateException(
            GameUpdateErrorCodes.CheckFailed,
            "Could not check the Hytale client version. "
            + string.Join(" ", failures)
            + " Run: rl hytale install --allow-download to sign in, or configure a mirror with "
            + "rl hytale mirror add.");
    }

    private static bool Same(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeZip(string path) =>
        path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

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
