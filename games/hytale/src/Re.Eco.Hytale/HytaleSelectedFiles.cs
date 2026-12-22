using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>One staged user-selected host file inside a module-owned root. The private staging
/// directory is removed on dispose; an unstaged in-process path is never deleted.</summary>
internal sealed class StagedHytaleFile : IDisposable
{
    private readonly string? _directory;

    internal StagedHytaleFile(string path, string originalPath, string? directory)
    {
        Path = path;
        OriginalPath = originalPath;
        _directory = directory;
    }

    /// <summary>The path the module reads: the host-staged copy or the original when no host
    /// selected-file seam is composed.</summary>
    public string Path { get; }

    /// <summary>The path the person selected, preserved for display and diagnostics.</summary>
    public string OriginalPath { get; }

    public bool Staged => _directory is not null;

    public void Dispose()
    {
        if (_directory is null)
            return;
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Stages one host-selected file through <see cref="ISelectedFileAccess"/> into a fresh
/// module-owned scratch directory. The staged copy keeps its original file name so archive
/// formats, mod file names and PWR transition names still work after staging.</summary>
internal static class HytaleSelectedFiles
{
    public static async Task<StagedHytaleFile> StageAsync(
        ISelectedFileAccess? selectedFiles,
        string sourcePath,
        string? stagingRoot,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var full = System.IO.Path.GetFullPath(sourcePath.Trim());
        if (selectedFiles is null || string.IsNullOrWhiteSpace(stagingRoot))
            return new StagedHytaleFile(full, full, directory: null);
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetFullPath(stagingRoot),
            "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var staged = await selectedFiles.StageInputAsync(
                new SelectedFileStageRequest(full, directory), ct).ConfigureAwait(false);
            var fileName = System.IO.Path.GetFileName(full);
            var target = System.IO.Path.Combine(directory, fileName);
            var stagedPath = System.IO.Path.GetFullPath(staged.Path);
            if (!string.Equals(stagedPath, target, StringComparison.Ordinal))
                File.Move(stagedPath, target, overwrite: false);
            return new StagedHytaleFile(target, full, directory);
        }
        catch
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }
}
