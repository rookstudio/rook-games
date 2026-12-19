using FluentAssertions;
using Re.Abi;
using Re.Eco.Drg;
using Re.Module.Sdk;
using Re.Module.Testing;

namespace Re.Module.DrgMint.Tests;

public sealed class DrgMintModuleTests
{
    [Fact]
    public async Task ModuleContributesTheIntegrationProviderToTheOwnedPoint()
    {
        await using var host = await ModuleTestHost.StartAsync(
            new ILauncherModule[] { new OwnerModule(), new DrgMintModule() });

        var point = host.Host.ExtensionPoint<IDrgIntegrationProvider>(DrgIntegrationPoint.Id);
        point.Status.Should().Be(ExtensionPointStatus.Ready);
        var provider = point.Contributions.Should().ContainSingle().Which.Value;

        provider.Edits.Should().NotBeEmpty();
        provider.Files.Should().NotBeEmpty();
        provider.RuntimeFile.Should().NotBeNullOrEmpty();
        provider.RuntimeFileName.Should().Be("x3daudio1_7.dll");
    }

    private sealed class OwnerModule : ILauncherModule
    {
        public string Id => "test-drg-point-owner";

        public IReadOnlyList<ModuleCommandGroup> Groups => [];

        public void Configure(IModuleConfiguration builder) =>
            builder.AddPlugin(new PluginId("re.test.drg-point-owner"), new OwnerPlugin());
    }

    private sealed class OwnerPlugin : IPlugin
    {
        public void Configure(IPluginBuilder builder) =>
            builder.DefineExtensionPoint<IDrgIntegrationProvider>(
                DrgIntegrationPoint.Id, DrgIntegrationPoint.Policy);

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) =>
            Task.CompletedTask;
    }
}
