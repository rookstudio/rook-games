using Re.Eco.Minecraft.Content;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Packs;

/// <summary>The one place a resolved pack generation's downloads become kernel steps: one governed
/// fetch per declared file, each a net read from a declared host paired with a write to the
/// content-addressed generation target, promised by the publisher digest the resolver already
/// validated and bounded by the exact size the manifest declared. The first mirror is the address a
/// step reaches; a plan may reach only a host somebody consented to, so a pack that lists a mirror
/// outside every declared source reads as an ecosystem defect at plan time rather than a capability
/// denial mid-apply.
///
/// <para>Overrides are deliberately not built here: they are archive-staged, not fetched, and their
/// apply is a separate projection over the pack file itself, kept out of the download path so this
/// stays exactly the one promised read/write pair a fetch is.</para></summary>
internal static class PackGenerationSteps
{
    internal const string FetchSchema = "eco.minecraft/pack-fetch@1";

    public static IReadOnlyList<PlannedStep> Build(PackGenerationRecipe recipe, string subject)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return [.. recipe.Downloads.Select(download => Fetch(subject, recipe.Generation, download))];
    }

    // Reconciliation can repair a verified source, never the player's live copy.
    internal static ContentPackKind? AssetKind(string target)
    {
        if (!target.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return null;
        var slash = target.IndexOf('/');
        if (slash < 0 || target.LastIndexOf('/') != slash)
            return null;
        return target[..slash] switch
        {
            "resourcepacks" => ContentPackKind.Resource,
            "shaderpacks" => ContentPackKind.Shader,
            _ => null,
        };
    }

    internal static string AssetSource(string generation, string target) =>
        $"pack-assets/{generation}/{target}";

    private static PlannedStep Fetch(string subject, string generation, PlannedPackDownload download)
    {
        var target = Layout.Target(subject, AssetKind(download.Target) is null
            ? download.Target
            : AssetSource(generation, download.Target));

        // The first mirror is the primary address; a pack declares mirrors in preference order, and
        // the platform's own retry reaches the rest. Each is proven credential-free HTTPS by the
        // planner, and the address is proven declared here.
        var url = download.Mirrors.Count > 0
            ? download.Mirrors[0].AbsoluteUri
            : throw new PackResolutionException(
                $"Pack download '{download.Target}' has no mirror to fetch from.");
        return new PlannedStep(
            new StepEnvelope(
                new StepId(target),
                [
                    new Effect("net", Layout.Declared(url), Write: false,
                        ExactBytes: download.ExactSize),
                    new Effect("fs", target, Write: true),
                ],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(FetchSchema, default)),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [target] = download.Promise,
            });
    }
}
