using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Contracts.Commands;
using Re.Eco.SS14;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.SS14;

/// <summary>The separate SS14 product surface: it exports the operations, completion sources and
/// commands a terminal or GUI reads, and never adds game logic to the launcher core.</summary>
internal sealed class SS14ProductPlugin(
    SS14Game game,
    ILaunchWorkflow? launchWorkflow,
    bool machineReadable = false,
    IProgress<GameProgress>? progress = null,
    IGameLaunchGate? launchGate = null,
    IAccountLaunchWorkflow? accountLaunchWorkflow = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.ss14");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ISS14Operations>(_ => new SS14Operations(
            game,
            new SS14Launch(game),
            launchWorkflow,
            machineReadable,
            progress,
            new SS14LauncherJournal(game.Root),
            launchGate,
            accountLaunchWorkflow));
        builder.Export<ISS14ServerListing>(_ => new SS14ServerListing(game));
        builder.Export<ISS14AccountListing>(_ => new SS14AccountListing(game));
        builder.Export<ISS14EngineListing>(_ => new SS14EngineListing(game));
        builder.Export<ISS14HubListing>(_ => new SS14HubListing(game));
        builder.AddCommandsFromAssembly(
            typeof(SS14ProductPlugin).Assembly,
            typeof(ISS14Operations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Favorite and history addresses a server completer offers.</summary>
internal sealed class SS14ServerListing(SS14Game game) : ISS14ServerListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        return
        [
            .. document.Favorites.Select(favorite => new CompletionCandidate(
                favorite.Address,
                (favorite.Name ?? "favorite") + " · favorite")),
            .. document.History
                .Where(entry => !document.Favorites.Any(favorite =>
                    string.Equals(favorite.Address, entry.Address, StringComparison.OrdinalIgnoreCase)))
                .Select(entry => new CompletionCandidate(
                    entry.Address,
                    (entry.Name ?? "history") + " · history")),
        ];
    }
}

/// <summary>SS14 account usernames a completer offers.</summary>
internal sealed class SS14AccountListing(SS14Game game) : ISS14AccountListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        if (game.Accounts is null)
            return [];
        var accounts = await game.Accounts.ListAsync(ct).ConfigureAwait(false);
        return
        [
            .. accounts.Select(account => new CompletionCandidate(
                account.Username,
                $"{account.Id} · {account.Provider}")),
        ];
    }
}

/// <summary>Installed engine versions a completer offers.</summary>
internal sealed class SS14EngineListing(SS14Game game) : ISS14EngineListing
{
    public Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CompletionCandidate>>(
        [
            .. game.Engines.ListInstalled().Select(engine => new CompletionCandidate(
                engine.Version,
                engine.Present ? "installed" : "missing archive")),
        ]);
}

/// <summary>Configured hub ids a completer offers.</summary>
internal sealed class SS14HubListing(SS14Game game) : ISS14HubListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        var hubs = await game.HubListAsync(ct).ConfigureAwait(false);
        return
        [
            .. hubs.Select(hub => new CompletionCandidate(
                hub.Id,
                $"{hub.Name} · {hub.Url}" + (hub.Official ? " · official" : string.Empty))),
        ];
    }
}
