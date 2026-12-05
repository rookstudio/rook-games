using Re.Module.Minecraft;
using Re.Contracts.Commands;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Supplies the instance completer its candidates from live durable state, described the
/// way a person reads them: name, Minecraft version, loader, and a note on the selected one. Lives
/// in the composition root because only it sees both the surface's completion port and the
/// ecosystem's instance registry.</summary>
internal sealed class MinecraftInstanceListing(MinecraftInstanceRegistry registry) : IInstanceListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var selected = await registry.SelectedAsync(ct).ConfigureAwait(false);
        var all = await registry.ListAsync(ct).ConfigureAwait(false);
        return all
            .OrderBy(instance => instance.Id, StringComparer.Ordinal)
            .Select(instance => new CompletionCandidate(instance.Id, Describe(instance, selected?.Id)))
            .ToArray();
    }

    private static string Describe(MinecraftInstance instance, string? selectedId)
    {
        var description = $"{instance.DisplayName} — Minecraft {instance.GameVersion}";
        if (instance.Loader is { } loader)
            description += $" + {LoaderName(loader.Uid)} {loader.Version}";
        if (instance.Group is { } group)
            description += $" [{group}]";
        if (instance.Id == selectedId)
            description += " (selected)";
        return description;
    }

    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        _ => uid,
    };
}
