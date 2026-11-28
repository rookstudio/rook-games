using Re.Abi;

namespace Re.Eco.Minecraft.Catalog;

/// <summary>The governed version catalog as durable product state: the resolved metadata index the
/// last <c>version refresh</c> reached, persisted so <c>version list</c> and <c>version show</c> read
/// what the launcher last governed rather than resolving the source live on every call. A refresh is
/// the only writer, so what a listing shows changes exactly when a person refreshes it — and it keeps
/// working with no network once refreshed.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftCatalogSnapshot
{
    public const string ComponentId = "eco.minecraft/catalog";
    public const int SchemaVersion = 1;

    /// <summary>The single durable key. The governed catalog is one record, not a per-instance one,
    /// so it is stored under a fixed id and read back by the same.</summary>
    public const string CurrentId = "current";

    /// <summary>The durable key, always <see cref="CurrentId"/>.</summary>
    public required string Id { get; init; }

    /// <summary>When the refresh that produced this catalog reached the source, ISO-8601 UTC, so a
    /// listing can report the catalog's age without a machine clock reaching the read path.</summary>
    public required string RefreshedUtc { get; init; }

    /// <summary>The resolved index the refresh persisted. Versions and loaders are projected from it
    /// by the same pure logic a live read uses, so a governed listing equals what the source served
    /// at refresh time.</summary>
    public required IReadOnlyList<CatalogComponent> Components { get; init; }
}
