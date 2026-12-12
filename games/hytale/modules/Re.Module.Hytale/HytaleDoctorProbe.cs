using Re.Accounts;
using Re.Application.Doctor;
using Re.Eco.Hytale;

namespace Re.Module.Hytale;

/// <summary>Read-only Hytale diagnostics. Every finding names local evidence and a remediation;
/// nothing here starts the game, downloads a file or writes state.</summary>
internal sealed class HytaleDoctorProbe(HytaleGame game, HytaleAccounts? accounts = null)
    : IDoctorProbe
{
    internal const string InstallMissing = "hytale.install-missing";
    internal const string ClientMissing = "hytale.client-missing";
    internal const string GameDirectoryMissing = "hytale.game-directory-missing";
    internal const string AssetsMissing = "hytale.assets-missing";
    internal const string InstanceMissing = "hytale.instance-missing";
    internal const string ProfileMissing = "hytale.profile-missing";
    internal const string ProfileNotSelected = "hytale.profile-not-selected";
    internal const string JavaMissing = "hytale.java-missing";
    internal const string JavaIncompatible = "hytale.java-incompatible";
    internal const string JavaUnverified = "hytale.java-unverified";
    internal const string UserDataMissing = "hytale.user-data-missing";
    internal const string ModsUnreadable = "hytale.mods-unreadable";
    internal const string UpdatePending = "hytale.update-pending";
    internal const string InstallInterrupted = "hytale.install-interrupted";

    /// <inheritdoc />
    public string Id => "hytale";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        HytaleStatus status;
        try
        {
            status = await game.StatusAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return
            [
                new DoctorFinding(
                    DoctorCodes.ProbeFailed,
                    DoctorSeverity.Error,
                    "repair-hytale-state"),
            ];
        }

        Account? account = null;
        if (accounts is not null)
        {
            try
            {
                account = await accounts.SelectedAsync(ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Account lookup is display evidence; the probe still reports local readiness.
            }
        }

        var findings = new List<DoctorFinding>();
        if (!status.Discovery.AnyInstalled)
        {
            findings.Add(new DoctorFinding(
                InstallMissing,
                DoctorSeverity.Error,
                "install-hytale-launcher"));
        }

        var instance = status.SelectedInstance;
        if (instance is not null)
        {
            if (!Directory.Exists(instance.GameDirectory))
            {
                var recoverable = RecoverableBackup(instance.GameDirectory);
                findings.Add(new DoctorFinding(
                    recoverable ? InstallInterrupted : GameDirectoryMissing,
                    DoctorSeverity.Error,
                    recoverable ? "install-hytale-launcher" : "repair-hytale-instance"));
            }
            else if (HytaleClientMarker.TryReadFor(instance.GameDirectory)?.PendingBuild is { })
            {
                findings.Add(new DoctorFinding(
                    UpdatePending,
                    DoctorSeverity.Warning,
                    "rl-game-update-apply"));
            }
            if (!File.Exists(HytaleLayout.ClientExecutable(instance.GameDirectory)))
            {
                findings.Add(new DoctorFinding(
                    ClientMissing,
                    DoctorSeverity.Error,
                    "install-hytale-launcher"));
            }
            if (!AssetsPresent(instance.GameDirectory))
            {
                findings.Add(new DoctorFinding(
                    AssetsMissing,
                    DoctorSeverity.Warning,
                    "launch-official-launcher-once"));
            }
            if (!Directory.Exists(instance.UserDataDirectory))
            {
                findings.Add(new DoctorFinding(
                    UserDataMissing,
                    DoctorSeverity.Information,
                    "launch-hytale-once"));
            }
            else if (!ModsReadable(instance.UserDataDirectory))
            {
                findings.Add(new DoctorFinding(
                    ModsUnreadable,
                    DoctorSeverity.Warning,
                    "fix-hytale-mods-permissions"));
            }
        }
        else if (status.ClientInstalled)
        {
            findings.Add(new DoctorFinding(
                InstanceMissing,
                DoctorSeverity.Warning,
                "rl-hytale-setup"));
        }

        if (account is null && status.Profiles.Count == 0)
        {
            findings.Add(new DoctorFinding(
                ProfileMissing,
                DoctorSeverity.Warning,
                "rl-hytale-profile-create"));
        }
        else if (account is null && status.SelectedProfile is null)
        {
            findings.Add(new DoctorFinding(
                ProfileNotSelected,
                DoctorSeverity.Warning,
                "rl-hytale-profile-use"));
        }

        if (!status.JavaFound)
        {
            findings.Add(new DoctorFinding(
                JavaMissing,
                DoctorSeverity.Error,
                "install-java-25"));
        }
        else
        {
            var java = await game.Java.InspectAsync(status.JavaExecutable, ct)
                .ConfigureAwait(false);
            if (java.Major is null)
            {
                findings.Add(new DoctorFinding(
                    JavaUnverified,
                    DoctorSeverity.Warning,
                    "rl-hytale-instance-java"));
            }
            else if (!java.Compatible)
            {
                findings.Add(new DoctorFinding(
                    JavaIncompatible,
                    DoctorSeverity.Warning,
                    "install-java-25"));
            }
        }

        return findings;
    }

    private static bool RecoverableBackup(string gameDirectory)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameDirectory));
            var parent = Path.GetDirectoryName(full);
            return parent is not null
                && Directory.GetDirectories(
                    parent,
                    Path.GetFileName(full) + ".old-*").Length > 0;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool AssetsPresent(string gameDirectory) =>
        Directory.Exists(HytaleLayout.AssetsDirectory(gameDirectory))
        || File.Exists(HytaleLayout.AssetsArchive(gameDirectory));

    private static bool ModsReadable(string userDataDirectory)
    {
        var mods = HytaleLayout.Mods(userDataDirectory);
        if (!Directory.Exists(mods))
            return true;
        try
        {
            _ = Directory.EnumerateFileSystemEntries(mods).FirstOrDefault();
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
