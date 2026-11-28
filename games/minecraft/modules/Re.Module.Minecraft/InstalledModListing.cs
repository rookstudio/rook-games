using Re.Module.Minecraft;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Mods;

namespace Re.Module.Minecraft;

/// <summary>Supplies the installed-mod completer its candidates from one instance's durable mod
/// desired-state, described by enabled state. Lives in the composition root because only it sees
/// both the surface's completion port and the ecosystem's mod registry. Reads durable state only —
/// never a provider search.</summary>
internal sealed class MinecraftInstalledModListing(MinecraftModRegistry registry) : IInstalledModListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(
        string instanceId, CancellationToken ct)
    {
        try
        {
            var roots = await registry.ListAsync(instanceId, ct).ConfigureAwait(false);
            var state = await registry.GetAsync(instanceId, ct).ConfigureAwait(false);
            var versions = (state.Active?.Mods ?? [])
                .Select(pin => pin.Artifact)
                .Concat((state.Pending?.Mods ?? []).Select(pin => pin.Artifact))
                .GroupBy(artifact => (artifact.Provider, artifact.ProjectId))
                .ToDictionary(group => group.Key, group => group.First().Version);
            return roots
                .Select(root =>
                {
                    var version = versions.GetValueOrDefault((root.Provider, root.ProjectId));
                    var description = root.Enabled ? "enabled" : "disabled";
                    if (version is not null)
                        description += $" · {version}";
                    return new CompletionCandidate(
                        $"{root.Provider}:{root.ProjectId}", description);
                })
                .ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // A half-typed or unknown instance is not an error a keypress should surface.
            return [];
        }
    }
}
