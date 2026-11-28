using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Packs;

/// <summary>The one place a resolved pack's override files become kernel steps: one admission per
/// override, each a bounded read of the entry from the local archive the person imported paired with
/// a write to the confined instance target, promised by the digest the resolver already validated.
///
/// <para>An override has no published address to fetch - its bytes live only inside the archive - so
/// its source effect is the archive entry and the run admits it through a local-archive source rather
/// than the network. The write target is the instance root joined to the override's confined path,
/// exactly the way a download's is; whether that target enters user-owned storage or already exists
/// was consented at plan time, so this only builds the steps that consent authorized.</para></summary>
internal static class PackOverrideSteps
{
    internal const string AdmitSchema = "eco.minecraft/pack-override@1";

    /// <summary>The effect family a local archive entry is read under.</summary>
    internal const string SourceKind = "file";

    public static IReadOnlyList<PlannedStep> Build(PackGenerationRecipe recipe, string subject)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return [.. recipe.Overrides.Select(item => Admit(subject, item))];
    }

    private static PlannedStep Admit(string subject, PlannedPackOverride item)
    {
        var target = Layout.Target(subject, item.Target);
        return new PlannedStep(
            new StepEnvelope(
                new StepId(target),
                [
                    new Effect(SourceKind, item.ArchiveEntry, Write: false, ExactBytes: item.ExactSize),
                    new Effect("fs", target, Write: true),
                ],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(AdmitSchema, default)),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [target] = item.Promise,
            });
    }
}
