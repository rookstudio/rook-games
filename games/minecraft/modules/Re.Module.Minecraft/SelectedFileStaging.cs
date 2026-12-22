using Re.GameKit;

namespace Re.Module.Minecraft;

/// <summary>Host-mediated selected-file staging for Minecraft commands. User-selected inputs are
/// copied by the host into the module cache before any archive or jar read, and module-produced
/// outputs are written under the cache first and then exported by the host to the exact selected
/// destination. Direct filesystem access is only used by hosts that provide no selected-file seam
/// (the in-process test fixtures and legacy hosts).</summary>
internal sealed class MinecraftStagedInput : IDisposable
{
    private readonly string? _directory;

    private MinecraftStagedInput(string path, string? directory)
    {
        Path = path;
        _directory = directory;
    }

    public string Path { get; }

    public static async Task<MinecraftStagedInput> StageAsync(
        string sourcePath,
        ISelectedFileAccess? selectedFiles,
        string scratchRoot,
        CancellationToken ct)
    {
        var source = System.IO.Path.GetFullPath(sourcePath);
        if (selectedFiles is null)
            return new MinecraftStagedInput(source, directory: null);

        var root = System.IO.Path.GetFullPath(scratchRoot);
        Directory.CreateDirectory(root);
        var directory = System.IO.Path.Combine(
            root, "selected-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var staged = await selectedFiles.StageInputAsync(
                new SelectedFileStageRequest(source, directory), ct).ConfigureAwait(false);
            var stagedPath = System.IO.Path.GetFullPath(staged.Path);
            var originalName = System.IO.Path.GetFileName(source);
            if (!string.IsNullOrEmpty(originalName)
                && !string.Equals(
                    System.IO.Path.GetFileName(stagedPath), originalName, StringComparison.Ordinal))
            {
                var renamed = System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(stagedPath) ?? directory, originalName);
                try
                {
                    File.Move(stagedPath, renamed);
                    stagedPath = System.IO.Path.GetFullPath(renamed);
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or NotSupportedException)
                {
                    // Keeping the host's staged path is safe; callers preserve names explicitly
                    // when the archive itself depends on the file name.
                }
            }
            return new MinecraftStagedInput(stagedPath, directory);
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    public void Dispose() => TryDeleteDirectory(_directory);

    private static void TryDeleteDirectory(string? directory)
    {
        if (directory is null)
            return;
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
        }
    }
}

internal static class SelectedFileStaging
{
    public static string CreateExportPath(string scratchRoot, string extension)
    {
        var root = System.IO.Path.GetFullPath(scratchRoot);
        Directory.CreateDirectory(root);
        return System.IO.Path.Combine(
            root, $"export-{Guid.NewGuid():N}{extension}");
    }

    public static async Task<ExportedSelectedFile> ExportAsync(
        ISelectedFileAccess selectedFiles,
        string stagedPath,
        string destinationPath,
        bool replace,
        CancellationToken ct)
    {
        var destination = System.IO.Path.GetFullPath(destinationPath);
        var parent = System.IO.Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(parent))
        {
            try
            {
                // An in-process trusted host historically created the destination parent; a guest
                // cannot write outside its roots, so there this fails closed and the host's
                // selected-file export reports the missing directory.
                Directory.CreateDirectory(parent);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or NotSupportedException)
            {
            }
        }
        try
        {
            return await selectedFiles.ExportOutputAsync(
                new SelectedFileExportRequest(
                    System.IO.Path.GetFullPath(stagedPath),
                    destination,
                    replace),
                ct).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(stagedPath);
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
        }
    }
}
