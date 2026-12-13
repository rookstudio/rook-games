using Re.Eco.Sunrise;

namespace Re.Module.Sunrise;

/// <summary>Resolves a target id the way every Sunrise surface names an instance: by id first,
/// then by one unique display name. Ambiguity is not a guess.</summary>
internal static class SunriseTargets
{
    internal static bool TryFind(
        IReadOnlyList<SunriseLocalInstance> instances,
        string idOrName,
        out SunriseLocalInstance instance)
    {
        var byId = instances.FirstOrDefault(item =>
            string.Equals(item.Id, idOrName, StringComparison.Ordinal));
        if (byId is not null)
        {
            instance = byId;
            return true;
        }

        var matches = instances
            .Where(item => string.Equals(item.Name, idOrName, StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToArray();
        if (matches.Length == 1)
        {
            instance = matches[0];
            return true;
        }

        instance = null!;
        return false;
    }
}
