using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise;

/// <summary>Sunrise as a second real ecosystem. It owns one kind of subject and contributes only
/// the verbs it can honestly serve: describe local settings and start the installed game binary
/// itself. Installation, preparation, local instances and the session projection are all rl's.</summary>
public sealed class SunrisePlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("eco.sunrise");

    /// <summary>This ecosystem's opaque subject kind.</summary>
    public const string Kind = "eco:sunrise/instance";

    /// <summary>The account step that proves the Minecraft licence Sunrise needs: sign in to any
    /// provider that advertises the official Java session capability.</summary>
    public const string LicenseCommand =
        "rl account login-capability minecraft:java-session";

    /// <summary>What the platform cannot promise about a Sunrise Play: the kernel starts the game
    /// binary itself, and the session comes from the selected rl account.</summary>
    public const string LaunchCaveat =
        "rl starts the Sunrise game binary directly. The selected online account in rl supplies "
        + "a read-once Mojang session; no separate launcher process is involved. Play needs a "
        + "Microsoft account that owns Minecraft: Java Edition.";

    /// <summary>What offline Play means: a local profile, no Microsoft session and no online
    /// services, but still only for a person whose selected account proves a Microsoft Minecraft
    /// licence; the game itself starts directly.</summary>
    public const string OfflineLaunchCaveat =
        "Offline Play starts the Sunrise game binary with a local player name, without a Microsoft "
        + "session. It is available only after a Microsoft account that owns Minecraft: Java "
        + "Edition signed in and was selected. Single-player works; online servers and "
        + "account-bound features do not.";

    private readonly ISunriseLauncher _launcher;
    private readonly SunriseSettings _settings;
    private readonly SunriseStorage _storage;
    private readonly SunriseLaunch _launch;
    private readonly Action<IStore>? _activateStore;

    /// <summary>Creates the ecosystem over a local state, game layout and optional platform
    /// session source; tests use this seam without a Sunrise install.</summary>
    public SunrisePlugin(
        ISunriseLauncher launcher,
        ISunriseGames? games = null,
        ISunriseSessionSource? sessions = null)
        : this(launcher, games, sessions, activateStore: null)
    {
    }

    /// <summary>Creates the ecosystem and hands the host's activated, migration-aware store to the
    /// module that owns the local instance state. Kept internal: the ecosystem never asks a plugin
    /// for a store on its own.</summary>
    internal SunrisePlugin(
        ISunriseLauncher launcher,
        ISunriseGames? games,
        ISunriseSessionSource? sessions,
        Action<IStore>? activateStore)
    {
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _settings = new SunriseSettings(_launcher);
        _storage = new SunriseStorage(_launcher);
        _launch = new SunriseLaunch(_launcher, games, sessions);
        _activateStore = activateStore;
    }

    /// <summary>The launcher reader this ecosystem was built over.</summary>
    public ISunriseLauncher Launcher => _launcher;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                [Aspects.Presentable, Aspects.Launchable, Aspects.Snapshotable],
                DisplayName: "Sunrise instance"));

        builder.Export<IStorageBoundaryProvider>(_ => _storage);
        builder.Export<ISnapshotable>(_ => new SunriseSnapshots(_storage));
        builder.Export<IPresentable>(_ => _settings);
        builder.Export<ILaunchable>(_ => _launch);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        // Status and storage reads share the local instance state; binding the activated store
        // here as well keeps them valid whichever Sunrise plugin the host activates first.
        _activateStore?.Invoke(context.Store);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
