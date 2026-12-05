namespace Re.Eco.Minecraft.Instances;

/// <summary>Input for creating one durable named instance.</summary>
internal sealed record CreateMinecraftInstance(
    string Id,
    string DisplayName,
    string GameVersion,
    MinecraftLoader? Loader = null,
    string? SelectedAccountId = null,
    MinecraftJavaPolicy? Java = null,
    MinecraftLaunchSettings? Launch = null,
    long DesiredModRevision = 0,
    MinecraftPackProvenance? Pack = null,
    string? Group = null,
    string? Notes = null);

internal sealed class MinecraftInstanceNotFoundException(string id)
    : InvalidOperationException($"Minecraft instance '{id}' does not exist.");

internal sealed class MinecraftInstanceAlreadyExistsException(string id)
    : InvalidOperationException($"Minecraft instance '{id}' already exists.");

internal sealed class MinecraftInstanceAmbiguousException(
    string reference, IReadOnlyList<string> ids)
    : InvalidOperationException(
        $"Minecraft instance '{reference}' matches {ids.Count} instances; "
        + "use the instance id instead: " + string.Join(", ", ids) + ".");
