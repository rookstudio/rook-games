using Re.Abi;

namespace Re.Eco.Drg;

/// <summary>The single-slot contract between the official DRG module and an optional integration
/// provider. The point is intra-ecosystem: it composes DRG product behavior, not a cross-game verb.</summary>
public static class DrgIntegrationPoint
{
    /// <summary>Stable point id; the version suffix is part of the contract, not the assembly.</summary>
    public static readonly ExtensionPointId Id = new("drg/integration@1");

    /// <summary>One provider, explicit conflict, unsigned so the documented DrgMint package can
    /// contribute before it has a signing key. A refused candidate is visible in the point status.</summary>
    public static readonly ExtensionPointPolicy Policy = new(
        Cardinality.One,
        Ordering.Priority,
        OnConflict.Fail,
        TrustLevel.Unsigned,
        WireMode.InProcessOnly);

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
