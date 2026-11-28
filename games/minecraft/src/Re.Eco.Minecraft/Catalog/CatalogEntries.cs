namespace Re.Eco.Minecraft.Catalog;

/// <summary>A catalog profile the product may display before it can install every profile.</summary>
internal enum MinecraftProfile
{
    Vanilla,
    Fabric,
    Forge,
    NeoForge,
    Quilt,
    LiteLoader,
    UnknownLoader,
}

/// <summary>A version offered by the Minecraft catalog.</summary>
internal sealed record MinecraftVersionEntry(
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>A loader version compatible with one selected Minecraft version.</summary>
internal sealed record MinecraftLoaderEntry(
    MinecraftProfile Profile,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    bool Supported);

/// <summary>One resolved index entry in the neutral shape the catalog projects versions and loaders
/// from. It is deliberately not ReLib's <c>MetaComponentRef</c>: the governed catalog persists these
/// in durable product state, so the launcher owns their shape rather than pinning it to the engine's
/// wire type. <see cref="IsLoader"/> distinguishes a loader from the game; the two Minecraft-version
/// fields carry a loader's compatibility exactly as the index declared it.</summary>
internal sealed record CatalogComponent(
    bool IsLoader,
    string Uid,
    string Version,
    string? Name,
    string? ReleaseType,
    string? ReleaseTime,
    bool Recommended,
    string? McVersion,
    string? McVersionRange);
