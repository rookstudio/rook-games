using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld;

/// <summary>RimWorld's neutral content-sort provider. It reads the one local install's active mods,
/// rules and duplicates, builds the same <see cref="ContentSortEntry"/> set the sorter uses, and
/// returns the platform planner's order and conflicts without writing <c>ModsConfig.xml</c>.</summary>
internal sealed class RimWorldSortProvider(RimWorldWorkspace workspace) : IContentSortProvider
{
    /// <inheritdoc />
    public string GameId => RimWorldGameStatus.EcosystemId;

    /// <inheritdoc />
    public Task<ContentSortPlan> PlanAsync(
        ContentSortProviderRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        RequireInstance(request.InstanceId);
        var status = workspace.Status();
        if (!status.Found)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                "RimWorld is not installed, so there is no load order to plan.");
        }

        var active = status.Mods.Where(mod => mod.Active).ToArray();
        var duplicates = status.Mods
            .GroupBy(mod => mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => new RimWorldDuplicate(
                group.Key,
                group.Select(mod => mod.Path).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray()))
            .ToArray();
        var plan = RimWorldSorter.Plan(
            request.InstanceId,
            active,
            status.GameVersion,
            duplicates,
            workspace.Rules);
        return Task.FromResult(plan);
    }

    private static void RequireInstance(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"A RimWorld content sort needs an instance id; use '{ContentInstanceIds.Single}'.");
        }

        if (!string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance,
                $"RimWorld exposes one install as '{ContentInstanceIds.Single}', not '{instanceId}'.");
        }
    }
}
