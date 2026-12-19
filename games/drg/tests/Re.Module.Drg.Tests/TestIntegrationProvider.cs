using Re.Abi;
using Re.Eco.Drg;
using Re.Module.Sdk;

namespace Re.Module.Drg.Tests;

/// <summary>A second module that exports the test provider, mirroring the real DrgMint module's
/// late registration instead of seeding the service bag before the official module runs.</summary>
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
        builder.Contribute<IDrgIntegrationProvider>(
            DrgIntegrationPoint.Id, new TestIntegrationProvider());
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) =>
        Task.CompletedTask;
}

/// <summary>A provider with no cooked edits and a small runtime file. Module tests exercise the
/// official host path; the real asset plan lives in the separate provider package.</summary>
internal sealed class TestIntegrationProvider : IDrgIntegrationProvider
{
    public static readonly byte[] Runtime = [0x4D, 0x5A, 0x00, 0x01, 0x02, 0x03];

    public IReadOnlyList<DrgAssetEdit> Edits => [];

    public IReadOnlyDictionary<string, byte[]> Files => new Dictionary<string, byte[]>();

    public IReadOnlyList<string> LaunchArguments => [];

    public byte[]? RuntimeFile => Runtime;

    public string RuntimeFileName => "x3daudio1_7.dll";

    public bool IsCurrentRuntimeFile(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            return File.ReadAllBytes(path).SequenceEqual(Runtime);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
