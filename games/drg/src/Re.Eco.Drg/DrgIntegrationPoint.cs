using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>The single-slot contract between the official DRG module and an optional integration
/// provider. The point is intra-ecosystem: it composes DRG product behavior, not a cross-game verb.</summary>
public static class DrgIntegrationPoint
{
    /// <summary>Stable point id; the version suffix is part of the contract, not the assembly.</summary>
    public static readonly ExtensionPointId Id = new("drg/integration@2");

    /// <summary>The versioned contract this point serves. The provider identity, asset plan and
    /// runtime file are described through bounded strict JSON operations.</summary>
    public static readonly ExtensionPointContract Contract = new(
        Id,
        "drg/integration-contract@1",
        Version: 1,
        Digest: null);

    /// <summary>The bounded operation set the point exposes.</summary>
    public static readonly IReadOnlyList<string> Operations =
        ["describe", "export", "apply-edit"];

    /// <summary>The stable operation ids.</summary>
    public const string DescribeOperation = "describe";

    /// <summary>Requests the provider export its runtime file and cooked files to a scratch root.</summary>
    public const string ExportOperation = "export";

    /// <summary>Requests one cooked asset edit by stable edit id.</summary>
    public const string ApplyEditOperation = "apply-edit";

    /// <summary>The declaration the owner plugin registers for the point.</summary>
    public static ExtensionPointContractDeclaration Declaration => new(Contract, Operations);

    /// <summary>One provider, explicit conflict, unsigned so an independently published provider
    /// package can contribute without a signing key. The wire mode is serializable because every
    /// operation crosses as bounded strict JSON.</summary>
    public static readonly ExtensionPointPolicy Policy = new(
        Cardinality.One,
        Ordering.Priority,
        OnConflict.Fail,
        TrustLevel.Unsigned,
        WireMode.Serializable);

    /// <summary>A stable refusal for a consumer that cannot use the point. Returns null when the
    /// point is ready, including the valid zero-provider state.</summary>
    public static string? Refusal(ExtensionPointStatus status) => status switch
    {
        ExtensionPointStatus.Ready => null,
        ExtensionPointStatus.Conflicted =>
            "Two DRG integration providers are installed; the single slot refuses both. "
            + "Remove one provider, then run: rl drg mods apply --allow-write.",
        ExtensionPointStatus.DeniedByTrust =>
            "The DRG integration provider is below the point's trust minimum. Update or sign "
            + "the provider, then retry.",
        ExtensionPointStatus.Misconfigured =>
            "The DRG integration point is misconfigured. Reinstall the provider with a matching "
            + "contract version.",
        _ => "The DRG integration point is unavailable.",
    };

    /// <summary>The stable machine code for a refused point.</summary>
    public static string Code(ExtensionPointStatus status) => status switch
    {
        ExtensionPointStatus.Conflicted => "drg.provider-conflict",
        ExtensionPointStatus.DeniedByTrust => "drg.provider-denied",
        ExtensionPointStatus.Misconfigured => "drg.provider-misconfigured",
        _ => "drg.provider-unavailable",
    };

    /// <summary>Launch arguments a provider may append without user consent. The list is exact;
    /// an unknown argument is refused instead of handed to Steam.</summary>
    public static readonly IReadOnlySet<string> AllowedLaunchArguments =
        new HashSet<string>(StringComparer.Ordinal) { "-disablemodding" };

    /// <summary>True only for an argument in the provider allowlist.</summary>
    public static bool IsAllowedLaunchArgument(string argument) =>
        AllowedLaunchArguments.Contains(argument);
}

/// <summary>A typed DRG refusal that the command layer can turn into a stable product error.</summary>
public sealed class DrgIntegrationException(string code, string message)
    : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
