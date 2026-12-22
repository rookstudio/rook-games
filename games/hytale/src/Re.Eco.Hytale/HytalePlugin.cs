using Re.Abi;
using Re.Platform;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.Hytale;

/// <summary>Hytale as a platform ecosystem. It owns one subject kind, declares the storage its
/// game and user data occupy, describes read-only settings, names a byte-exact save/mod snapshot
/// and starts the stock client in offline or authenticated mode under the process supervisor.</summary>
public sealed class HytalePlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.hytale");

    /// <summary>This ecosystem's opaque subject kind.</summary>
    public const string Kind = "eco:hytale/instance";

    private readonly HytaleStorage _storage;
    private readonly HytaleSnapshots _snapshots;
    private readonly HytaleSettings _settings;
    private readonly HytaleLaunch _launch;

    /// <summary>Creates the ecosystem over local state, discovery and the optional account
    /// surface.</summary>
    public HytalePlugin(
        HytaleGame game,
        HytaleAccounts? accounts = null,
        Func<bool>? isRunning = null,
        IPlayStats? stats = null,
        IPlatformEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        _storage = new HytaleStorage(game);
        _snapshots = new HytaleSnapshots(game);
        _settings = new HytaleSettings(game);
        _launch = new HytaleLaunch(game, isRunning, accounts, stats, environment);
    }

    /// <summary>The launch path, so a product command sets its one-shot overrides.</summary>
    public HytaleLaunch Launch => _launch;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Presentable, Aspects.Launchable, Aspects.Snapshotable],
                DisplayName: "Hytale instance"));
        builder.Export<IStorageBoundaryProvider>(_ => _storage);
        builder.Export<ISnapshotable>(_ => _snapshots);
        builder.Export<IPresentable>(_ => _settings);
        builder.Export<ILaunchable>(_ => _launch);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
