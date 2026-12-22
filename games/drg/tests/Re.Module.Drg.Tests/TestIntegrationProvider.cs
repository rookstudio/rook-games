using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Eco.Drg;
using Re.Module.Sdk;

namespace Re.Module.Drg.Tests;

/// <summary>A second module that exports the test provider contract, mirroring the real DrgMint
/// module's late registration instead of seeding the service bag before the official module runs.</summary>
internal sealed class TestIntegrationProviderModule(
    string providerPluginId = "re.test.drg-provider",
    string moduleId = "test-drg-provider") : ILauncherModule
{
    public string Id => moduleId;

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddPlugin(
            new PluginId(providerPluginId),
            new TestIntegrationProviderPlugin());
    }
}

internal sealed class TestIntegrationProviderPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Contribute(
            DrgIntegrationPoint.Id,
            new ExtensionContractContribution(
                TestIntegrationContract.DescriptorText,
                TestIntegrationContract.HandleAsync),
            new ContributionMeta(0, "DRG test integration provider")
            {
                Id = "test",
            });
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) =>
        Task.CompletedTask;
}

/// <summary>The bounded contract handler the test provider contributes: a small runtime file and
/// no cooked edits. Module tests exercise the official host contract lane; the real asset plan
/// lives in the separate provider package.</summary>
internal static class TestIntegrationContract
{
    internal const string ProviderId = "test-drg-provider";
    internal const string ProviderVersion = "1.0.0";

    private static readonly Lazy<byte[]> LazyDescriptor = new(
        () => DrgIntegrationJson.SerializeDescriptor(TestIntegrationProvider.Descriptor));

    private static readonly Lazy<string> LazyDescriptorText = new(
        () => Encoding.UTF8.GetString(LazyDescriptor.Value));

    public static byte[] DescriptorBytes => LazyDescriptor.Value;

    public static string DescriptorText => LazyDescriptorText.Value;

    public static ValueTask<ExtensionOperationReply> HandleAsync(
        string operation,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return ValueTask.FromCanceled<ExtensionOperationReply>(ct);
        try
        {
            return operation switch
            {
                DrgIntegrationPoint.DescribeOperation => ValueTask.FromResult(Describe(request)),
                DrgIntegrationPoint.ExportOperation => ValueTask.FromResult(ExportReply(request)),
                DrgIntegrationPoint.ApplyEditOperation => ValueTask.FromResult(
                    ExtensionOperationReply.Failure(
                        "drg.edit-unknown",
                        "The test provider supplies no asset edits.")),
                _ => ValueTask.FromResult(ExtensionOperationReply.Failure(
                    "extension.operation-unknown",
                    $"The test contract does not declare operation '{operation}'.")),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ValueTask.FromResult(ExtensionOperationReply.Failure(
                "drg.export-invalid", exception.Message));
        }
    }

    private static ExtensionOperationReply Describe(ReadOnlyMemory<byte> request)
    {
        try
        {
            DrgIntegrationJson.ParseDescribeRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return ExtensionOperationReply.Failure("drg.request-invalid", exception.Message);
        }
        return ExtensionOperationReply.Success(DescriptorBytes);
    }

    private static ExtensionOperationReply ExportReply(ReadOnlyMemory<byte> request)
    {
        string targetDirectory;
        try
        {
            targetDirectory = DrgIntegrationJson.ParseExportRequest(request);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return ExtensionOperationReply.Failure("drg.request-invalid", exception.Message);
        }
        var export = Export(targetDirectory);
        return ExtensionOperationReply.Success(
            DrgIntegrationJson.SerializeExportReply(export.RuntimePath, export.FilesRoot));
    }

    public static DrgIntegrationExport Export(string targetDirectory)
    {
        var runtimeDir = Path.Combine(targetDirectory, "runtime");
        var filesDir = Path.Combine(targetDirectory, "files");
        Directory.CreateDirectory(runtimeDir);
        Directory.CreateDirectory(filesDir);
        var runtimePath = Path.Combine(runtimeDir, TestIntegrationProvider.RuntimeFileName);
        File.WriteAllBytes(runtimePath, TestIntegrationProvider.Runtime);
        return new DrgIntegrationExport(runtimePath, filesDir);
    }

    public static ValueTask ApplyEditAsync(string edit, string assetPath, CancellationToken ct) =>
        throw new DrgIntegrationException(
            "drg.edit-unknown", $"The test provider has no edit '{edit}'.");
}

/// <summary>The in-process source tests hand the integrator for build/plan paths that do not go
/// through the plugin host.</summary>
internal sealed class TestIntegrationSource : IDrgIntegrationSource
{
    public ValueTask<DrgIntegrationSnapshot> SnapshotAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TestIntegrationProvider.CreateSnapshot());
    }

    public ValueTask<DrgIntegrationExport> ExportAsync(
        string targetDirectory,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TestIntegrationContract.Export(targetDirectory));
    }

    public ValueTask ApplyEditAsync(
        string edit,
        string assetPath,
        CancellationToken ct = default) =>
        TestIntegrationContract.ApplyEditAsync(edit, assetPath, ct);
}

internal static class TestIntegrationProvider
{
    public static readonly byte[] Runtime = [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03];

    public const string RuntimeFileName = "x3daudio1_7.dll";

    private static readonly Lazy<DrgIntegrationDescriptor> LazyDescriptor = new(() =>
    {
        var digest = DrgIntegrationJson.ComputeFilesDigest(
            Array.Empty<(string Path, byte[] Bytes)>());
        return new DrgIntegrationDescriptor(
            TestIntegrationContract.ProviderId,
            TestIntegrationContract.ProviderVersion,
            [],
            RuntimeFileName,
            Convert.ToHexStringLower(SHA256.HashData(Runtime)),
            Runtime.Length,
            digest,
            0,
            []);
    });

    public static DrgIntegrationDescriptor Descriptor => LazyDescriptor.Value;

    public static DrgIntegrationSnapshot CreateSnapshot()
    {
        var descriptor = Descriptor;
        return new DrgIntegrationSnapshot(
            ExtensionPointStatus.Ready,
            descriptor,
            descriptor.Id,
            descriptor.Version,
            DrgIntegrationJson.CacheKey(descriptor));
    }
}
