using Re.Application.Doctor;
using Re.Platform.Local.Metadata;

namespace Re.Module.Minecraft;

/// <summary>Reads the health of Minecraft's publisher-metadata cache for the platform doctor.</summary>
internal sealed class MinecraftMetadataCacheInspection(string cacheRoot) : IMetadataCacheInspection
{
    private readonly string _cacheRoot =
        !string.IsNullOrWhiteSpace(cacheRoot)
            ? cacheRoot
            : throw new ArgumentException("A metadata cache root is required.", nameof(cacheRoot));

    /// <inheritdoc />
    public Task<MetadataCacheHealth> ReadHealthAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var health = LocalMetadataCache.InspectHealth(_cacheRoot) switch
        {
            MetadataCacheRootHealth.Ok => MetadataCacheHealth.Ok,
            MetadataCacheRootHealth.Absent => MetadataCacheHealth.Absent,
            _ => MetadataCacheHealth.Unreadable,
        };
        return Task.FromResult(health);
    }
}
