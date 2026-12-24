using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.SS14;

/// <summary>SS14 as a platform ecosystem. It declares two subject kinds — a live server session and
/// a local content bundle — plus the writable root both share and the launch path the router
/// resolves.</summary>
public sealed class SS14Plugin : IPlugin
{
    private readonly SS14Game _game;
    private readonly SS14Launch _launch;
    private readonly SS14StorageBoundary _storage;
    private readonly SS14Settings _settings;

    /// <summary>Creates the ecosystem over the local SS14 domain.</summary>
    public SS14Plugin(SS14Game game)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _launch = new SS14Launch(game);
        _storage = new SS14StorageBoundary(game);
        _settings = new SS14Settings(game);
    }

    /// <summary>The launch path, exposed so the product command can describe a plan without a
    /// second ecosystem instance.</summary>
    public SS14Launch Launch => _launch;

    /// <summary>The domain services.</summary>
    public SS14Game Game => _game;

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                SS14Kinds.Server,
                [Aspects.Presentable, Aspects.Launchable],
                "SS14 server session"));
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                SS14Kinds.Bundle,
                [Aspects.Presentable, Aspects.Launchable],
                "SS14 content bundle"));
        builder.Export<IStorageBoundaryProvider>(_ => _storage);
        builder.Export<IPresentable>(_ => _settings);
        builder.Export<ILaunchable>(_ => _launch);
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _game.BindStore(context.Store);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The single writable root every SS14 subject shares: engines, content, loader files and
/// user session data. The account credential lives in the platform vault, never in this tree.</summary>
public sealed class SS14StorageBoundary(SS14Game game) : IStorageBoundaryProvider
{
    private readonly SS14Game _game = game ?? throw new ArgumentNullException(nameof(game));

    /// <inheritdoc />
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, SS14Kinds.Server, StringComparison.Ordinal)
            && !string.Equals(subject.Kind, SS14Kinds.Bundle, StringComparison.Ordinal))
        {
            throw new SS14Exception(
                "ss14.subject-kind",
                $"'{subject.Kind}' is not an SS14 subject.");
        }
        return Task.FromResult(new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", _game.Root, Custody.Owned)],
            [
                new SealedSubtreeDeclaration(
                    "fs",
                    Path.Combine(_game.Root, "loader"),
                    "ss14-launcher-integrity",
                    Custody.Owned),
                new SealedSubtreeDeclaration(
                    "fs",
                    _game.Content.DatabasePath,
                    "ss14-content-integrity",
                    Custody.Owned),
            ]));
    }
}

/// <summary>Read-only settings for one SS14 subject; a GUI form must not imply it can edit the
/// server's build or the shared content root.</summary>
public sealed class SS14Settings(SS14Game game) : IPresentable
{
    private readonly SS14Game _game = game ?? throw new ArgumentNullException(nameof(game));

    /// <inheritdoc />
    public async Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, SS14Kinds.Server, StringComparison.Ordinal)
            && !string.Equals(subject.Kind, SS14Kinds.Bundle, StringComparison.Ordinal))
        {
            throw new SS14Exception(
                "ss14.subject-kind",
                $"'{subject.Kind}' is not an SS14 subject.");
        }
        var status = await _game.StatusAsync(ct).ConfigureAwait(false);
        return Project(_game, status);
    }

    internal static IReadOnlyList<SettingField> Project(SS14Game game, SS14LocalStatus status)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(status);
        return
        [
            ReadOnly("root", "string", "SS14 data root", game.Root),
            ReadOnly("server", "string", "Selected server", status.State.LastServerAddress),
            ReadOnly("account", "string", "Selected SS14 account", status.Account?.Username),
            .. ProjectCounts(status.Engines.Count, status.Versions.Count),
            ReadOnly("extraArguments", "string", "Extra engine arguments",
                status.State.ExtraArguments),
        ];
    }

    internal static IReadOnlyList<SettingField> ProjectCounts(int engines, int content) =>
    [
        ReadOnly("engines", "int", "Installed engines",
            engines.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ReadOnly("content", "int", "Cached content versions",
            content.ToString(System.Globalization.CultureInfo.InvariantCulture)),
    ];

    private static SettingField ReadOnly(string name, string type, string label, string? value) =>
        new(name, type, label, value, Choices: null, ReadOnly: true);
}
