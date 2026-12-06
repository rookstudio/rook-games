using System.Globalization;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Valheim;

/// <summary>The direct local launch as one resolved invocation: the executable, the argument tokens
/// in order, the working directory and the Steam environment authentication needs.</summary>
/// <param name="Executable">Absolute executable (the BepInEx script when it is present).</param>
/// <param name="Arguments">Argument tokens, the script's game directory first when a script runs.</param>
/// <param name="WorkingArea">The game install directory the process starts in.</param>
/// <param name="Mode">A human-readable mode: <c>direct-bepinex</c> or <c>direct-vanilla</c>.</param>
/// <param name="Environment">Environment additions by variable name.</param>
/// <param name="Warning">A loader caveat, or null when the loader is installed.</param>
/// <param name="Loader">The loader state the invocation was planned against.</param>
public sealed record ValheimLocalLaunch(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingArea,
    string Mode,
    IReadOnlyDictionary<string, string> Environment,
    string? Warning,
    ValheimLoaderState Loader);

/// <summary>Starts Valheim through the platform process boundary. Steam handoff is deliberately not
/// here: that is the client's app launch, untouched by the kernel. This launch is the local one and
/// keeps the same executable, argument order, working directory, Steam environment and refusals the
/// module always had.</summary>
public sealed class ValheimLaunch : ILaunchable
{
    private readonly ValheimGame _game;
    private readonly Func<bool> _isGameRunning;
    private readonly object _gate = new();
    private IReadOnlyList<string> _arguments = [];

    /// <summary>Creates the launch over read-only game discovery.</summary>
    public ValheimLaunch(ValheimGame game, Func<bool>? isGameRunning = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;
    }

    /// <summary>Sets the extra game arguments for the next launch. A product command supplies the
    /// person's <c>--args</c> here; the kernel launch surface itself carries no free-form argument
    /// list.</summary>
    public void SetArguments(IReadOnlyList<string>? arguments)
    {
        lock (_gate)
            _arguments = arguments?.ToArray() ?? [];
    }

    /// <summary>Forgets any extra arguments a preview left behind.</summary>
    public void ClearArguments()
    {
        lock (_gate)
            _arguments = [];
    }

    /// <summary>Resolves the local invocation without starting anything, or throws the same refusal
    /// a launch would report.</summary>
    public async Task<ValheimLocalLaunch> DescribeLocalAsync(CancellationToken ct)
    {
        var status = await _game.StatusAsync(ct).ConfigureAwait(false);
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Valheim is already running. Close it before starting another session.");
        }
        if (!status.App.Installed)
        {
            throw new InvalidOperationException(
                "Valheim is not installed. Install it through Steam, then run: rl valheim status");
        }
        if (status.App is not { Executable: { } executable, InstallDirectory: { } gameDirectory })
        {
            throw new InvalidOperationException(
                "Valheim's executable was not found; Steam may still be downloading the game.");
        }

        var useScript = status.Loader.Installed
            && !OperatingSystem.IsWindows()
            && _game.Layout.StartScriptPath is { } script
            && File.Exists(script);
        var arguments = new List<string>();
        if (useScript)
            arguments.Add(gameDirectory);
        lock (_gate)
            arguments.AddRange(_arguments);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SteamAppId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
            ["SteamGameId"] = ValheimSteam.AppId.ToString(CultureInfo.InvariantCulture),
        };
        return new ValheimLocalLaunch(
            useScript ? _game.Layout.StartScriptPath! : executable,
            arguments,
            gameDirectory,
            useScript ? "direct-bepinex" : "direct-vanilla",
            environment,
            status.Loader.Installed
                ? null
                : "The BepInEx loader is not installed; mods will not load. Run: "
                    + "rl valheim loader install --allow-network --allow-write",
            status.Loader);
    }

    /// <inheritdoc />
    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ValidateSubject(subject);
        ArgumentNullException.ThrowIfNull(request);
        var local = await DescribeLocalAsync(ct).ConfigureAwait(false);
        return new LaunchDescription(
            local.Executable,
            local.Arguments,
            local.WorkingArea,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            local.Warning,
            Play: new PlayDescriptor(
                "eco:valheim",
                "Valheim",
                subject.Id,
                subject.Id,
                request.Identity?.Id,
                Loader: local.Loader.Version))
        {
            // The description carries the Steam identity the direct start needs, so a preview and
            // an approved launch show and use the same environment.
            Environment = local.Environment,
        };
    }

    /// <inheritdoc />
    public Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ValidateSubject(subject);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);

        // The approved description is the single source of truth: its executable, arguments and
        // environment are exactly what was previewed, so nothing is rebuilt here.
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            approved.Environment,
            approved.Secrets,
            WaitForExit: true,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Platform);
        return starter.StartAsync(spec, ct);
    }

    private static void ValidateSubject(EntityRef subject)
    {
        if (!string.Equals(subject.Kind, ValheimPlugin.Kind, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{subject.Kind}' is not a Valheim profile subject.", nameof(subject));
        }
    }
}
