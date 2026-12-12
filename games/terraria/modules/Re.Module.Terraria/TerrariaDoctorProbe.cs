using Re.Application.Doctor;
using Re.Eco.Terraria;

namespace Re.Module.Terraria;

/// <summary>Read-only Terraria/Steam diagnostics. Every finding names the local evidence and a
/// remediation; nothing here starts Steam, writes enabled.json or uses the network.</summary>
internal sealed class TerrariaDoctorProbe(TerrariaGame game) : IDoctorProbe
{
    internal const string SteamMissing = "terraria.steam-missing";
    internal const string ManifestUnreadable = "terraria.manifest-unreadable";
    internal const string AppMissing = "terraria.app-missing";
    internal const string ModsDirectoryAbsent = "terraria.mods-directory-absent";
    internal const string BootstrapPending = "terraria.bootstrap-pending";
    internal const string EnabledListUnwritable = "terraria.enabled-list-unwritable";
    internal const string WorkshopContentMissing = "terraria.workshop-content-missing";
    internal const string ModFileIssue = "terraria.mod-file-issue";
    internal const string SteamDlc = "terraria.steam-dlc";

    /// <inheritdoc />
    public string Id => "terraria.steam";

    /// <inheritdoc />
    public DoctorArea Area => DoctorArea.Ecosystem;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var findings = new List<DoctorFinding>();
        if (!status.SteamFound)
        {
            findings.Add(new DoctorFinding(
                SteamMissing,
                DoctorSeverity.Error,
                "install-steam"));
            return findings;
        }

        foreach (var issue in status.ManifestIssues)
        {
            findings.Add(new DoctorFinding(
                ManifestUnreadable,
                DoctorSeverity.Warning,
                "repair-steam-manifest"));
        }

        var dlc = status.Vanilla.DlcAppIds
            .Concat(status.TModLoader.DlcAppIds)
            .Distinct()
            .Order()
            .ToArray();
        if (dlc.Length > 0)
        {
            findings.Add(new DoctorFinding(
                SteamDlc, DoctorSeverity.Information, "check-steam-dlc")
            {
                Message = "Steam records DLC app id(s) "
                    + string.Join(", ", dlc)
                    + "; Terraria has no content-folder mapping to reconcile.",
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["appIds"] = string.Join(",", dlc),
                },
            });
        }

        foreach (var issue in status.WorkshopIssues)
        {
            findings.Add(new DoctorFinding(
                WorkshopContentMissing, DoctorSeverity.Warning,
                "reinstall-terraria-workshop-content")
            {
                Message = issue.Reason,
                Details = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["appId"] = issue.AppId.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    ["itemId"] = issue.ItemId.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                },
            });
        }

        foreach (var issue in status.ModIssues)
        {
            findings.Add(new DoctorFinding(
                ModFileIssue, DoctorSeverity.Warning, "repair-tmodloader-mod")
            {
                Message = $"{issue.File}: {issue.Reason}",
            });
        }

        if (!status.Vanilla.Installed)
        {
            findings.Add(new DoctorFinding(
                AppMissing,
                DoctorSeverity.Warning,
                "install-terraria"));
        }

        if (!status.TModLoader.Installed)
        {
            findings.Add(new DoctorFinding(
                AppMissing,
                DoctorSeverity.Warning,
                "install-tmodloader"));
        }

        if (status.TModLoader.Installed && status.Bootstrap.Pending)
        {
            findings.Add(new DoctorFinding(
                BootstrapPending,
                DoctorSeverity.Information,
                "launch-tmodloader-once"));
        }

        if (!Directory.Exists(status.Layout.Mods))
        {
            findings.Add(new DoctorFinding(
                ModsDirectoryAbsent,
                DoctorSeverity.Information,
                "launch-tmodloader-once"));
        }
        else if (!CanWriteDirectory(status.Layout.Mods))
        {
            findings.Add(new DoctorFinding(
                EnabledListUnwritable,
                DoctorSeverity.Warning,
                "fix-mods-directory-permissions"));
        }

        return findings;
    }

    private static bool CanWriteDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return !File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly);
        }

        var mode = File.GetUnixFileMode(path);
        const UnixFileMode write = UnixFileMode.UserWrite
            | UnixFileMode.GroupWrite
            | UnixFileMode.OtherWrite;
        return (mode & write) != 0;
    }
}
