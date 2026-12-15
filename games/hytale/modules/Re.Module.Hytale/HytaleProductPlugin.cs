using Re.Abi;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>The separate Hytale product surface. It owns offline profiles, instance records,
/// mods and the selected runtime, and routes Play through the same consented launch workflow as
/// every other ecosystem.</summary>
internal sealed class HytaleProductPlugin(
    HytaleGame game,
    HytaleLaunch launch,
    HytaleInstaller installer,
    HytaleMirrors mirrors,
    LaunchWorkflow? launchWorkflow,
    bool machineReadable = false,
    IProgress<Re.Application.OperationProgress>? progress = null,
    IPlayStats? stats = null,
    HytaleAccounts? accounts = null,
    DaemonGateway? daemon = null,
    IGameLaunchGate? launchGate = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.hytale");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IHytaleOperations>(_ => new HytaleOperations(
            game, launch, installer, mirrors, launchWorkflow, machineReadable, progress, stats,
            accounts, launchGate));
        builder.Export<IHytaleInstanceListing>(_ => new HytaleInstanceListing(game));
        builder.Export<IHytaleProfileListing>(_ => new HytaleProfileListing(game));
        builder.Export<IHytaleWorldOperations>(_ => new HytaleWorldOperations(game));
        builder.Export<IHytaleInstanceAdminOperations>(
            _ => new HytaleInstanceAdminOperations(game));
        builder.Export<IHytaleLogOperations>(_ =>
            new HytaleLogOperations(game, daemon, machineReadable));
        builder.AddHytaleCommands();
        builder.AddHytaleWorldCommands();
        builder.AddCommandsFromAssembly(
            typeof(HytaleInstanceAdminOperations).Assembly,
            typeof(IHytaleInstanceAdminOperations));
        builder.AddCommandsFromAssembly(
            typeof(HytaleLogOperations).Assembly,
            typeof(IHytaleLogOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Instance completion candidates read from durable state.</summary>
internal sealed class HytaleInstanceListing(HytaleGame game) : IHytaleInstanceListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        return
        [
            .. document.Instances.Select(instance => new CompletionCandidate(
                instance.Id,
                $"{instance.Name} \u00b7 {instance.Branch} \u00b7 {instance.Build ?? "latest"}")),
        ];
    }
}

/// <summary>Offline-profile completion candidates read from durable state.</summary>
internal sealed class HytaleProfileListing(HytaleGame game) : IHytaleProfileListing
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        return
        [
            .. document.Profiles.Select(profile => new CompletionCandidate(
                profile.Id,
                $"{profile.Name} \u00b7 {profile.Uuid}")),
        ];
    }
}
