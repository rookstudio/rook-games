using Re.Abi;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Eco.Hytale;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline;

/// <summary>Registers the separate local-test subject kind, its storage boundary, the launchable
/// and the command surface. The official Hytale subject kind is untouched.</summary>
internal sealed class HytaleOfflinePlugin(
    HytaleGame game,
    HytaleOfflineLaunch launch,
    LaunchWorkflow? workflow,
    HytaleOfflineCertificates? certificates = null,
    HytaleOfflineNode? node = null,
    DaemonGateway? daemon = null,
    HytaleOfflineNativeTrust? trust = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.hytale-offline");

    internal const string Kind = "eco:hytale-offline/instance";

    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Launchable],
                DisplayName: "Hytale local test instance"));
        builder.Export<IHytaleOfflineOperations>(
            _ => new HytaleOfflineOperations(
                game,
                launch,
                workflow,
                certificates,
                node,
                daemon,
                trust));
        builder.Export<IStorageBoundaryProvider>(_ => new HytaleOfflineStorage(game));
        builder.Export<ILaunchable>(_ => launch);
        builder.AddHytaleOfflineCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
