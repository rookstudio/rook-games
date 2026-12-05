using Re.GameKit;

namespace Re.Eco.Drg;

/// <summary>The cooked integration assets are embedded as one zip so the module stays a single
/// managed assembly. They are original Mint integration assets, redistributed under MIT; see
/// <c>THIRD-PARTY-MINT.txt</c> in the game corner.</summary>
internal static class DrgIntegrationAssets
{
    private const string ResourceName = "Re.Eco.Drg.integration.zip";
    private static readonly Lazy<IReadOnlyDictionary<string, byte[]>> Loaded = new(Load);

    /// <summary>Normalized pak path to bytes, including <c>FSD/Content/...</c>.</summary>
    public static IReadOnlyDictionary<string, byte[]> ReadAll() => Loaded.Value;

    private static IReadOnlyDictionary<string, byte[]> Load()
    {
        using var resource = typeof(DrgIntegrationAssets).Assembly
            .GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException(
                $"The embedded integration archive '{ResourceName}' is missing.");
        using var memory = new MemoryStream();
        resource.CopyTo(memory);
        IReadOnlyList<ArchiveEntryData> entries;
        try
        {
            entries = Archives.ReadAll(memory.ToArray(), new ArchiveLimits
            {
                MaxEntries = 512,
                MaxEntryBytes = 8 * 1024 * 1024,
                MaxTotalBytes = 64 * 1024 * 1024,
            });
        }
        catch (Exception exception) when (exception is PathSafetyException
            or ArchiveLimitException)
        {
            throw new InvalidOperationException(
                $"The embedded integration archive is malformed: {exception.Message}", exception);
        }
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
                continue;
            if (!entry.Path.StartsWith("FSD/", StringComparison.OrdinalIgnoreCase))
                continue;
            result[entry.Path] = entry.Content;
        }
        if (result.Count == 0)
            throw new InvalidOperationException("The embedded integration archive is empty.");
        return result;
    }
}
