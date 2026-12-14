using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>Maps every RimWorld conflict code onto the platform's stable neutral kind tokens.
/// The map is validated by <see cref="ContentConflictKindMap"/> and published through
/// <see cref="RimWorldGameStatus"/> so a surface never parses RimWorld diagnostics.</summary>
internal static class RimWorldConflictKinds
{
    /// <summary>The game code used when a requested package id is not installed.</summary>
    internal const string MissingCode = "missing";

    /// <summary>The validated game-code to neutral-kind aliases.</summary>
    internal static readonly ContentConflictKindMap Map = new(
        new KeyValuePair<string, string>[]
        {
            new(MissingCode, ContentSortConflictKinds.Missing),
            new(RimWorldDiagnosticCodes.MissingDependency, ContentSortConflictKinds.MissingMaster),
            new(RimWorldDiagnosticCodes.MissingActiveMod, ContentSortConflictKinds.MissingMaster),
            new(RimWorldDiagnosticCodes.MissingReference, ContentSortConflictKinds.MissingReference),
            new(RimWorldDiagnosticCodes.DuplicatePackageId, ContentSortConflictKinds.Duplicate),
            new(RimWorldDiagnosticCodes.Cycle, ContentSortConflictKinds.Cycle),
            new(RimWorldDiagnosticCodes.Incompatible, ContentSortConflictKinds.Incompatible),
            new(RimWorldDiagnosticCodes.BrokenDependency, ContentSortConflictKinds.MissingMaster),
            new(RimWorldDiagnosticCodes.ProfileMissingDependency,
                ContentSortConflictKinds.MissingMaster),
            new(RimWorldDiagnosticCodes.ProfileDependencyNotEnabled,
                ContentSortConflictKinds.MissingMaster),
            new(RimWorldDiagnosticCodes.DlcContentMissing, ContentSortConflictKinds.Missing),
            new(RimWorldDiagnosticCodes.ProfileMissingMod, ContentSortConflictKinds.Missing),
            new(RimWorldDiagnosticCodes.ProfileMissingDlc, ContentSortConflictKinds.Missing),
            new(RimWorldDiagnosticCodes.MissingAbout, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.InvalidPackageId, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.UnreadableAbout, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.UnsupportedVersion, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.UnreadableModsConfig, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.NoLoadFolder, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.LoadFolderMissing, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.RuleConflict, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.UnusedFramework, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.UnreadableRules, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.AutoEnabled, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.DlcManifestMismatch, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.DlcUnknownApp, ContentSortConflictKinds.Other),
            new(RimWorldDiagnosticCodes.ProfileVersionMismatch, ContentSortConflictKinds.Other),
        });

    /// <summary>Creates a neutral conflict from a RimWorld diagnostic code, falling back to
    /// <see cref="ContentSortConflictKinds.Other"/> for a code this build does not know.</summary>
    internal static ContentConflict Conflict(string packageId, string code, string message) =>
        Map.TryMap(code, out var kind)
            ? new ContentConflict(packageId, kind, message)
            : new ContentConflict(packageId, ContentSortConflictKinds.Other, message);
}
