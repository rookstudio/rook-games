using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Packs;

/// <summary>The one place a resolved pack's publisher-owned overrides become part of the repeatable
/// plan: one materialization per override, each a read of the blob the store already holds under the
/// override's own digest paired with a write to the confined instance target, promised by that same
/// digest. This is what lets <c>instance repair</c> restore an override deleted from a live instance —
/// its bytes were admitted to the content store when the archive was staged at import, so the plan can
/// name them again without the archive the person named ever being present.
///
/// <para>Only publisher-owned overrides are named here. A user-owned override lands in a sealed
/// subtree (<c>saves/</c>, <c>config/</c>, <c>screenshots/</c>, <c>resourcepacks/</c>): repair must not
/// overwrite a person's own edits, and the session's seals would refuse the write anyway, so those stay
/// import-time-only and are admitted from the archive by <see cref="PackOverrideSteps"/>.</para>
///
/// <para>A store read reaches nothing outside the machine, so the address it declares is a
/// content-addressed blob id, not a host; the session grants exactly the ids the plan names, so this
/// grants no more than the bytes the plan already promised.</para></summary>
internal static class PackOverrideStoreSteps
{
    internal const string MaterializeSchema = "eco.minecraft/pack-override-store@1";

    /// <summary>The effect family a blob is re-materialized from the content store under. Mirrors
    /// <c>LocalRealm.StoreSourceKind</c>, which this project cannot reference (contracts only, like the
    /// sample plugins); tests lock the equivalence.</summary>
    internal const string SourceKind = "store";

    public static IReadOnlyList<PlannedStep> Build(PackGenerationRecipe recipe, string subject)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return
        [
            .. recipe.Overrides
                .Where(item => item.Custody == PackOverrideCustody.PublisherOwned)
                .Where(item => MinecraftPackOwnership.IsEngineDeploymentTarget(item.Target))
                .Select(item => Materialize(subject, item)),
        ];
    }

    private static PlannedStep Materialize(string subject, PlannedPackOverride item)
    {
        var target = Layout.Target(subject, item.Target);
        return new PlannedStep(
            new StepEnvelope(
                new StepId(target),
                [
                    // The blob id the store is addressed by is the override's own promise: the store
                    // holds it under exactly that digest, so the read address and the write promise are
                    // the same string.
                    new Effect(SourceKind, item.Promise, Write: false, ExactBytes: item.ExactSize),
                    new Effect("fs", target, Write: true),
                ],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(MaterializeSchema, default)),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [target] = item.Promise,
            });
    }
}
