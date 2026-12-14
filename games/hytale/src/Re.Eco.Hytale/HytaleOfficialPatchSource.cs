using System.Globalization;
using System.Runtime.CompilerServices;
using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>Adapts Hytale's official signed patch endpoint to the shared artifact patch-plan
/// contract. The native plan is retained beside the artifact plan so the update path keeps the
/// published display labels, wharf signature URL and Butler journaling behavior.</summary>
internal sealed class HytaleOfficialPatchSource(
    HytaleInstaller installer,
    string patchline,
    int priority = 10_000) : IArtifactPatchSource
{
    private readonly ConditionalWeakTable<ArtifactPatchPlan, HytalePatchPlan> _plans = new();

    /// <inheritdoc />
    public string Id => "official";

    /// <inheritdoc />
    public int Priority => priority;

    /// <inheritdoc />
    public bool Enabled => true;

    /// <inheritdoc />
    public async Task<ArtifactPatchPlan> ResolvePatchPlanAsync(
        string baselineVersion,
        string? targetVersion = null,
        CancellationToken ct = default)
    {
        if (!int.TryParse(
                baselineVersion,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var baseline)
            || baseline <= 0)
        {
            throw new HytalePatchException(
                $"The official Hytale patch route needs a numeric baseline build; "
                + $"'{baselineVersion}' is not one.");
        }

        var native = await installer.ResolvePatchPlanAsync(patchline, baseline, ct)
            .ConfigureAwait(false)
            ?? throw new HytalePatchException(
                $"The official Hytale patch source published no route from build {baseline}.");

        if (!string.IsNullOrWhiteSpace(targetVersion))
        {
            if (int.TryParse(
                    targetVersion.Trim(),
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var targetBuild))
            {
                native = native.LimitToBuild(targetBuild)
                    ?? throw new HytalePatchException(
                        $"The official Hytale patch route from build {baseline} does not end at "
                        + $"build {targetBuild}.");
            }
            else
            {
                native = native.LimitToVersion(targetVersion)
                    ?? throw new HytalePatchException(
                        $"The official Hytale patch route from build {baseline} does not publish "
                        + $"version '{targetVersion}'.");
            }
        }

        if (native.Steps.Count == 0)
        {
            throw new HytalePatchException(
                $"The official Hytale patch route from build {baseline} has no steps.");
        }

        var steps = native.Steps
            .Select(step => new ArtifactPatchStep(
                step.From.ToString(CultureInfo.InvariantCulture),
                step.To.ToString(CultureInfo.InvariantCulture),
                step.Pwr,
                ProviderDigest: null,
                Headers: null,
                SignatureUrl: step.Sig))
            .ToArray();
        var plan = new ArtifactPatchPlan(
            native.FromBuild.ToString(CultureInfo.InvariantCulture),
            steps,
            native.TargetBuild.ToString(CultureInfo.InvariantCulture));
        ArtifactPolicy.ValidatePatchPlan(plan);
        _plans.AddOrUpdate(plan, native);
        return plan;
    }

    /// <summary>Returns the official native plan behind one artifact plan this source produced.</summary>
    internal bool TryGetNativePlan(
        ArtifactPatchPlan plan,
        out HytalePatchPlan native)
    {
        if (_plans.TryGetValue(plan, out var found))
        {
            native = found;
            return true;
        }

        native = null!;
        return false;
    }
}
