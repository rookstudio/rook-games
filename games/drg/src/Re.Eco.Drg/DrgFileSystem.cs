namespace Re.Eco.Drg;

/// <summary>Best-effort file cleanup shared by the mod store and its fetcher.</summary>
internal static class DrgFileSystem
{
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; the operation result is the useful diagnostic.
        }
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort; cache cleanup must not mask the source result.
        }
    }
}
