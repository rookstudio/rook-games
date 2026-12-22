using Re.Abi;
using Re.Eco.Drg;
using Re.GameKit;

namespace Re.Eco.Drg.Tests;

/// <summary>An in-process contract source with a small runtime file and no cooked edits, so
/// library tests exercise the official build path without the separate provider package.</summary>
internal sealed class TestIntegrationProvider(bool withRuntime = true) : IDrgIntegrationSource
{
    public static readonly byte[] Runtime = [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03];

    public string Id { get; init; } = "test-drg-provider";

    public string Version { get; init; } = "1.0.0";

    public IReadOnlyList<string> LaunchArguments { get; init; } = [];

    public string RuntimeFileName { get; init; } = "x3daudio1_7.dll";

    public byte[] RuntimeBytes { get; init; } = Runtime;

    public bool WithRuntime { get; } = withRuntime;

    public bool ThrowOnSnapshot { get; init; }

    public bool ThrowOnExport { get; init; }

    public async ValueTask<DrgIntegrationSnapshot> SnapshotAsync(CancellationToken ct = default)
    {
        await Task.CompletedTask;
        ct.ThrowIfCancellationRequested();
        if (ThrowOnSnapshot)
            throw new InvalidOperationException("provider failure");
        return CreateSnapshot();
    }

    public DrgIntegrationSnapshot CreateSnapshot()
    {
        var descriptor = CreateDescriptor();
        return new DrgIntegrationSnapshot(
            ExtensionPointStatus.Ready,
            descriptor,
            descriptor.Id,
            descriptor.Version,
            DrgIntegrationJson.CacheKey(descriptor));
    }

    public DrgIntegrationDescriptor CreateDescriptor()
    {
        var digest = DrgIntegrationJson.ComputeFilesDigest(
            Array.Empty<(string Path, byte[] Bytes)>());
        return WithRuntime
            ? new DrgIntegrationDescriptor(
                Id,
                Version,
                LaunchArguments,
                RuntimeFileName,
                AtomicFile.Sha256(RuntimeBytes),
                RuntimeBytes.Length,
                digest,
                0,
                [])
            : new DrgIntegrationDescriptor(
                Id,
                Version,
                LaunchArguments,
                null,
                null,
                0,
                digest,
                0,
                []);
    }

    public ValueTask<DrgIntegrationExport> ExportAsync(
        string targetDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (ThrowOnExport)
            throw new InvalidOperationException("provider export failure");
        var runtimeDir = Path.Combine(targetDirectory, "runtime");
        var filesDir = Path.Combine(targetDirectory, "files");
        Directory.CreateDirectory(runtimeDir);
        Directory.CreateDirectory(filesDir);
        string? runtimePath = null;
        if (WithRuntime)
        {
            runtimePath = Path.Combine(runtimeDir, RuntimeFileName);
            File.WriteAllBytes(runtimePath, RuntimeBytes);
        }
        return ValueTask.FromResult(new DrgIntegrationExport(runtimePath, filesDir));
    }

    public ValueTask ApplyEditAsync(
        string edit,
        string assetPath,
        CancellationToken ct = default) =>
        ValueTask.FromException(new DrgIntegrationException(
            "drg.edit-unknown", $"The test provider has no edit '{edit}'."));
}
