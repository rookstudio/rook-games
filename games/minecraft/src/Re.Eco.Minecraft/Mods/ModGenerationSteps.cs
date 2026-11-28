using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Mods;

/// <summary>The one place a resolved mod generation becomes kernel steps: one governed fetch per
/// enabled pin, each a net read from a declared Modrinth host paired with a write to the
/// content-addressed generation tree, promised by the publisher digest the resolver already
/// validated. Both the change-time planner and an offline re-plan build their steps here, so an
/// interrupted install resumes with byte-identical ids and promises.</summary>
internal static class ModGenerationSteps
{
    internal const string FetchSchema = "eco.minecraft/mod-fetch@1";

    public static IReadOnlyList<PlannedStep> Build(ModGenerationRecipe recipe, string subject)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return [.. recipe.Items.Select(item => Fetch(subject, item))];
    }

    private static PlannedStep Fetch(string subject, ModGenerationItem item) => new(
        new StepEnvelope(
            // The target is the step id: one step, one file, and the id a person sees in a journal
            // is the mod that either arrived or did not.
            new StepId(Layout.Target(subject, item.Target)),
            [
                // The download URL is declared, not raw: a resolved artifact whose host nobody
                // consented to must read as an ecosystem defect at plan time, not a capability
                // denial mid-apply. The exact size bounds the body before it is read.
                new Effect("net", Layout.Declared(item.DownloadUrl.AbsoluteUri),
                    Write: false, ExactBytes: item.ExactSize),
                new Effect("fs", Layout.Target(subject, item.Target), Write: true),
            ],
            // A mod file is named by its digest-addressed generation path: placing it again from
            // the same promise is free, so the platform may interrupt any fetch and cut a barrier
            // anywhere without owing a compensation.
            Reversibility.Compensable,
            Interruptible: true,
            new Payload(FetchSchema, default)),
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Layout.Target(subject, item.Target)] = item.Promise,
        });
}
