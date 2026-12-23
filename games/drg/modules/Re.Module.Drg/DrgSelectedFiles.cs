using Re.GameKit;

namespace Re.Module.Drg;

/// <summary>One explicit local mod file prepared for <see cref="Re.Eco.Drg.DrgMods.AddAsync"/>.
/// When the host selected-file seam is present the file is copied into a fresh private staging
/// directory and keeps its original file name so mod naming and display semantics stay unchanged.
/// The staging directory is removed on dispose; an in-process fallback path is never deleted.</summary>
internal sealed class DrgStagedInput : IDisposable
{
    private readonly string? _directory;

    internal DrgStagedInput(string path, string originalPath, string? directory)
    {
        Path = path;
        OriginalPath = originalPath;
        _directory = directory;
    }

    /// <summary>The path the module reads: the host-staged copy or the original fallback path.</summary>
    public string Path { get; }

    /// <summary>The absolute path the person selected.</summary>
    public string OriginalPath { get; }

    /// <summary>True when the host copied the file into module-owned scratch space.</summary>
    public bool Staged => _directory is not null;

    public void Dispose()
    {
        if (_directory is not null)
            DrgSelectedFiles.TryDeleteDirectory(_directory);
    }
}

/// <summary>Stages one user-selected local mod file through <see cref="ISelectedFileAccess"/>
/// into a fresh module-owned directory below the DRG cache root. A host without the selected-file
/// seam (in-process tests) falls back to the original path.</summary>
internal static class DrgSelectedFiles
{
    public static async Task<DrgStagedInput> StageAsync(
        ISelectedFileAccess? selectedFiles,
        string sourcePath,
        string stagingRoot,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var original = System.IO.Path.GetFullPath(sourcePath.Trim());
        if (selectedFiles is null)
            return new DrgStagedInput(original, original, directory: null);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingRoot);
        var root = System.IO.Path.GetFullPath(stagingRoot);
        Directory.CreateDirectory(root);
        var directory = System.IO.Path.Combine(
            root, "stage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var staged = await selectedFiles.StageInputAsync(
                new SelectedFileStageRequest(original, directory), ct).ConfigureAwait(false);
            var stagedPath = System.IO.Path.GetFullPath(staged.Path);
            var fileName = System.IO.Path.GetFileName(original);
            var target = string.IsNullOrEmpty(fileName)
                ? stagedPath
                : System.IO.Path.Combine(directory, fileName);
            if (!string.Equals(stagedPath, target, StringComparison.Ordinal))
                File.Move(stagedPath, target, overwrite: false);
            return new DrgStagedInput(target, original, directory);
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    internal static void TryDeleteDirectory(string? directory)
    {
        if (directory is null)
            return;
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }
}
