using System.Security.Cryptography;
using Re.GameKit;
using Re.Platform;

namespace Re.Module.RimWorld.Tests;

/// <summary>A recording external handoff seam with no process start. It refuses by default so a
/// module test never opens a real URI handler or executable.</summary>
internal sealed class RecordingExternalHandoff : IExternalHandoff
{
    public List<ExternalHandoffRequest> Requests { get; } = [];

    public Func<ExternalHandoffRequest, ExternalHandoffResult> OnHandoff { get; set; } =
        request => new ExternalHandoffResult(
            false,
            "test.external-handoff",
            $"No external handoff is configured for '{request.Target}'.");

    public Task<ExternalHandoffResult> HandoffAsync(
        ExternalHandoffRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        return Task.FromResult(OnHandoff(request));
    }
}

/// <summary>A selected-file seam over the test temp tree. It performs the same private-copy and
/// exact-destination semantics the host owns, so module tests exercise their real code paths
/// without writing outside the temp tree.</summary>
internal sealed class TestSelectedFileAccess : ISelectedFileAccess
{
    public List<SelectedFileStageRequest> Staged { get; } = [];

    public List<SelectedFileExportRequest> Exported { get; } = [];

    public async Task<StagedSelectedFile> StageInputAsync(
        SelectedFileStageRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Staged.Add(request);
        if (!Path.IsPathFullyQualified(request.SourcePath)
            || !File.Exists(request.SourcePath)
            || Directory.Exists(request.SourcePath))
        {
            throw new InvalidOperationException(
                "The selected-file source is not an existing regular file or contains a symbolic link.");
        }
        if (!Path.IsPathFullyQualified(request.DestinationRoot)
            || !Directory.Exists(request.DestinationRoot))
        {
            throw new InvalidOperationException(
                "The selected-file destination directory does not exist or contains a symbolic link.");
        }
        var bytes = await File.ReadAllBytesAsync(request.SourcePath, ct).ConfigureAwait(false);
        var path = Path.Combine(
            request.DestinationRoot,
            ".selected-file-stage-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
        return new StagedSelectedFile(
            path,
            bytes.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public async Task<ExportedSelectedFile> ExportOutputAsync(
        SelectedFileExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Exported.Add(request);
        if (!Path.IsPathFullyQualified(request.SourcePath) || !File.Exists(request.SourcePath))
        {
            throw new InvalidOperationException(
                "The selected-file export source is not an existing regular file.");
        }
        var destination = Path.GetFullPath(request.DestinationPath);
        var parent = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
        {
            throw new InvalidOperationException(
                "The export destination directory does not exist or contains a symbolic link.");
        }
        if (File.Exists(destination) && !request.Replace)
        {
            throw new InvalidOperationException(
                "The export destination already exists; replacing it requires replace consent.");
        }
        var bytes = await File.ReadAllBytesAsync(request.SourcePath, ct).ConfigureAwait(false);
        await File.WriteAllBytesAsync(destination, bytes, ct).ConfigureAwait(false);
        return new ExportedSelectedFile(destination, bytes.LongLength);
    }
}

/// <summary>A directory staging seam over the test temp tree.</summary>
internal sealed class TestImportStaging : IImportStaging
{
    public List<ImportStagingRequest> Requests { get; } = [];

    public Task<StagedImportDirectory> StageDirectoryAsync(
        ImportStagingRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        Requests.Add(request);
        if (!Directory.Exists(request.SourcePath))
            throw new InvalidOperationException("The selected import source is not a directory.");
        if (!Directory.Exists(request.DestinationRoot))
        {
            throw new InvalidOperationException(
                "The import destination directory does not exist or contains a symbolic link.");
        }
        var target = Path.Combine(
            request.DestinationRoot,
            ".import-stage-" + Guid.NewGuid().ToString("N"));
        var files = 0;
        long bytes = 0;
        Copy(request.SourcePath, target, ref files, ref bytes);
        return Task.FromResult(new StagedImportDirectory(target, files, bytes));
    }

    private static void Copy(string source, string destination, ref int files, ref long bytes)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var target = Path.Combine(destination, Path.GetFileName(file));
            File.Copy(file, target);
            files++;
            bytes += new FileInfo(target).Length;
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            Copy(
                directory,
                Path.Combine(destination, Path.GetFileName(directory)),
                ref files,
                ref bytes);
        }
    }
}
