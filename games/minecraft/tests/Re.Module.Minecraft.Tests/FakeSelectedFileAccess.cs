using System.Security.Cryptography;
using Re.GameKit;

namespace Re.Module.Minecraft.Tests;

/// <summary>In-process selected-file staging over a test machine. Mirrors the host contract:
/// the source is copied into a private staged file under the requested writable root, and an
/// exported file is published at the selected destination after the same no-link and replace
/// checks the host performs.</summary>
internal sealed class FakeSelectedFileAccess : ISelectedFileAccess
{
    public List<SelectedFileStageRequest> Stages { get; } = [];

    public List<SelectedFileExportRequest> Exports { get; } = [];

    public Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default)
    {
        Stages.Add(request);
        var source = Path.GetFullPath(request.SourcePath);
        if (!File.Exists(source))
            throw new FileNotFoundException("The selected file does not exist.", source);
        var destinationRoot = Path.GetFullPath(request.DestinationRoot);
        if (!Directory.Exists(destinationRoot))
            throw new DirectoryNotFoundException(
                $"The selected-file destination directory '{destinationRoot}' does not exist.");
        var staged = Path.Combine(
            destinationRoot,
            ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
        var bytes = File.ReadAllBytes(source);
        File.WriteAllBytes(staged, bytes);
        return Task.FromResult(new StagedSelectedFile(
            staged,
            bytes.Length,
            Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    public Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default)
    {
        Exports.Add(request);
        var source = Path.GetFullPath(request.SourcePath);
        if (!File.Exists(source))
            throw new FileNotFoundException("The exported source file does not exist.", source);
        var destination = Path.GetFullPath(request.DestinationPath);
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
            throw new DirectoryNotFoundException(
                "The export destination directory does not exist.");
        if (HasLinkComponent(parent) || IsLink(destination))
            throw new InvalidOperationException(
                "The export destination contains a symbolic link.");
        if (Directory.Exists(destination))
            throw new InvalidOperationException(
                "The export destination is a directory, not a regular file.");
        if (File.Exists(destination) && !request.Replace)
            throw new IOException(
                "The export destination already exists; replacing it requires replace consent.");
        var temporary = Path.Combine(
            parent, ".selected-file-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = File.ReadAllBytes(source);
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, destination, overwrite: request.Replace);
            return Task.FromResult(new ExportedSelectedFile(destination, bytes.Length));
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (IOException)
            {
            }
        }
    }

    private static bool HasLinkComponent(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var current = root;
        foreach (var segment in full[root.Length..].Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (IsLink(current))
                return true;
        }
        return false;
    }

    private static bool IsLink(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
                return true;
            if (Directory.Exists(path) && new DirectoryInfo(path).LinkTarget is not null)
                return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
        }
        return false;
    }
}
