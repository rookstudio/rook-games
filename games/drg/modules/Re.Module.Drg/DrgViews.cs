using Re.Eco.Drg;

namespace Re.Module.Drg;

/// <summary>The typed payload of a Steam install preview or handoff.</summary>
public sealed record DrgInstallView(
    string Action,
    string? Command,
    string? Detail);

/// <summary>The typed payload of a play preview or Steam handoff.</summary>
public sealed record DrgPlayView(
    bool Accepted,
    bool Preview,
    string Action,
    string? Command,
    string? Error,
    string? Next,
    string? Warning,
    IReadOnlyList<string> Arguments,
    DrgIntegrationState Integration);

/// <summary>The typed payload of a mod listing or mutation.</summary>
public sealed record DrgModsView(
    IReadOnlyList<DrgInstalledMod> Mods,
    string Profile,
    DrgIntegrationState Integration)
{
    /// <summary>The add result when the command added sources.</summary>
    public DrgModAddResult? Add { get; init; }

    /// <summary>The profile audit when the command read the profile.</summary>
    public DrgAuditReport? Audit { get; init; }

    /// <summary>The mod.io update check when the command asked the catalogue.</summary>
    public DrgModIoUpdateReport? Updates { get; init; }
}

/// <summary>The typed payload of an apply or uninstall.</summary>
public sealed record DrgIntegrationView(
    DrgApplyResult? Apply,
    DrgUninstallResult? Uninstall,
    DrgIntegrationState State);

/// <summary>The typed payload of a profile listing.</summary>
public sealed record DrgProfilesView(
    IReadOnlyList<DrgProfileSummary> Profiles,
    string? Active);

/// <summary>The typed payload of one profile operation.</summary>
public sealed record DrgProfileView(
    DrgProfileSummary Profile,
    string? Previous,
    IReadOnlyList<string> Warnings);

/// <summary>The status payload adds the warnings the flat field list does not spell out.</summary>
public sealed record DrgStatusView(DrgStatus Status, IReadOnlyList<string> Warnings);

/// <summary>The typed payload of one profile audit.</summary>
public sealed record DrgAuditView(DrgAuditReport Report);

/// <summary>The typed payload of one library verification.</summary>
public sealed record DrgVerifyView(DrgVerifyReport Report);

/// <summary>The typed payload of a library garbage collection pass.</summary>
public sealed record DrgGcView(DrgGcReport Report);

/// <summary>The typed payload of a backup listing.</summary>
public sealed record DrgBackupsView(IReadOnlyList<DrgBackup> Backups);

/// <summary>The typed payload of a rollback.</summary>
public sealed record DrgRollbackView(DrgRollbackResult Result);

/// <summary>The typed payload of one doctor run.</summary>
public sealed record DrgDoctorView(DrgDoctorReport Report);
