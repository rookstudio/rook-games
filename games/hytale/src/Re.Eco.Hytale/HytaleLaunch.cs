using Re.Abi;
using Re.Accounts;
using Re.Kernel.Contracts;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.Hytale;

/// <summary>Starts the stock Hytale client in its own offline or authenticated mode. The launcher
/// never patches the client binary and never runs a local authentication server: offline launch
/// passes a local identity, online launch passes the official game-session tokens minted from the
/// selected account through a one-operation secret.</summary>
public sealed class HytaleLaunch : ILaunchable
{
    /// <summary>The argument placeholder for the official identity token.</summary>
    public const string IdentityTokenPlaceholder = "${re_hytale_identity_token}";

    /// <summary>The argument placeholder for the official session token.</summary>
    public const string SessionTokenPlaceholder = "${re_hytale_session_token}";

    /// <summary>What offline Play promises and what it does not.</summary>
    public const string OfflineCaveat =
        "Offline Play starts the stock Hytale client with a local name and UUID. This path is "
        + "unverified against current clients: some builds require an offline token, and a world "
        + "join may fail. Official servers and account-bound services reject an offline identity. "
        + "The launcher does not patch the client or run an authentication server. For local "
        + "testing without an account, use the separate unofficial hytale-offline module.";

    /// <summary>What online Play promises and what it does not.</summary>
    public const string OnlineCaveat =
        "Online Play asks Hytale for a fresh game session from the selected account and starts "
        + "the stock client with the official tokens. The tokens are injected at the process "
        + "boundary and never appear in the preview, journal or logs. The launcher does not patch "
        + "the client or run a local authentication server.";

    private readonly HytaleGame _game;
    private readonly HytaleAccounts? _accounts;
    private readonly IPlayStats? _stats;
    private readonly Func<bool> _isRunning;
    private readonly object _gate = new();
    private IReadOnlyList<string> _arguments = [];
    private string? _java;

    /// <summary>Creates the launch over local state, discovery and the optional account surface.</summary>
    public HytaleLaunch(
        HytaleGame game,
        Func<bool>? isRunning = null,
        HytaleAccounts? accounts = null,
        IPlayStats? stats = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _accounts = accounts;
        _stats = stats;
        _isRunning = isRunning ?? HytaleProcess.IsRunning;
    }

    /// <summary>Sets the extra client arguments and the Java override for the next launch.</summary>
    public void SetOverrides(IReadOnlyList<string>? arguments, string? javaExecutable)
    {
        lock (_gate)
        {
            _arguments = arguments?.ToArray() ?? [];
            _java = string.IsNullOrWhiteSpace(javaExecutable)
                ? null
                : Path.GetFullPath(javaExecutable.Trim());
        }
    }

    /// <summary>Forgets the last command's overrides.</summary>
    public void ClearOverrides()
    {
        lock (_gate)
        {
            _arguments = [];
            _java = null;
        }
    }

    /// <summary>Resolves the exact invocation without starting it. A product command uses this for
    /// a preview that shows the arguments the supervisor will receive.</summary>
    public async Task<HytaleLocalLaunch> DescribeLocalAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ResolveAsync(subject, request, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var resolved = await ResolveAsync(subject, request, ct).ConfigureAwait(false);
        return new LaunchDescription(
            resolved.Executable,
            resolved.Arguments,
            resolved.WorkingArea,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            resolved.Online ? OnlineCaveat : OfflineCaveat,
            Play: new PlayDescriptor(
                "eco:hytale",
                "Hytale",
                resolved.InstanceId,
                resolved.InstanceName,
                resolved.AccountId ?? resolved.ProfileId,
                resolved.Build,
                resolved.Branch))
        {
            Environment = DescribeEnvironment(
                resolved.WorkingArea,
                resolved.Environment),
        };
    }

    /// <inheritdoc />
    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);
        // The workflow has already created this operation's Starting session. RunningForAsync
        // deliberately ignores Starting, so this re-resolution still catches a different client
        // that attached to the instance between the preview and the approved start.
        var resolved = await ResolveAsync(subject, request, ct).ConfigureAwait(false);
        if (!string.Equals(approved.Executable, resolved.Executable, StringComparison.Ordinal)
            || !approved.Arguments.SequenceEqual(resolved.Arguments, StringComparer.Ordinal))
        {
            throw new HytaleException(
                "The Hytale instance, profile or account changed after the preview. Run Play "
                + "again so the new process is described and approved.");
        }

        var java = await _game.Java.InspectAsync(resolved.JavaExecutable, ct).ConfigureAwait(false);
        if (!java.Exists)
        {
            throw new HytaleException(
                "Hytale needs a Java 25 runtime, but the configured executable is missing. Run: "
                + "rl hytale java install --allow-download");
        }
        if (!java.Compatible)
        {
            throw new HytaleException(
                $"Hytale needs Java 25 or newer; '{resolved.JavaExecutable}' reports "
                + $"{java.Detail ?? "an unknown version"}. Run: rl hytale java install "
                + "--allow-download");
        }

        if (resolved.Online
            && (!approved.Secrets.ContainsKey(IdentityTokenPlaceholder)
                || !approved.Secrets.ContainsKey(SessionTokenPlaceholder)))
        {
            throw new HytaleException(
                "The approved online launch is missing its game-session material. Run Play "
                + "again so the account session is acquired and approved.");
        }

        Directory.CreateDirectory(resolved.UserDataDirectory);
        // The platform launch workflow mints provider material, projects it into the approved
        // description and owns the lease. This layer only passes those references to the kernel;
        // it never stores, logs or deletes a token itself.
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            approved.Environment,
            new Dictionary<string, SecretRef>(approved.Secrets, StringComparer.Ordinal),
            WaitForExit: true,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Platform);
        return await starter.StartAsync(spec, ct).ConfigureAwait(false);
    }

    /// <summary>The non-secret environment the client needs, computed from the resolved game
    /// directory when the launch is described. <see cref="StartAsync"/> never rebuilds it: the
    /// approved description is the one source of truth.</summary>
    private static Dictionary<string, string> DescribeEnvironment(
        string workingArea,
        IReadOnlyDictionary<string, string>? assigned)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        if (assigned is not null)
        {
            foreach (var (name, value) in assigned)
                environment[name] = value;
        }
        if (!OperatingSystem.IsLinux())
            return environment;
        var clientDirectory = Path.Combine(workingArea, "Client");
        var existing = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        environment["LD_LIBRARY_PATH"] = string.IsNullOrWhiteSpace(existing)
            ? clientDirectory
            : clientDirectory + ":" + existing;
        return environment;
    }

    private async Task<bool> IsRunningAsync(string instanceId, CancellationToken ct)
    {
        if (_stats is null)
            return _isRunning();
        try
        {
            return await _stats.RunningForAsync("eco:hytale", instanceId, ct)
                .ConfigureAwait(false) is not null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return _isRunning();
        }
    }

    private async Task<HytaleLocalLaunch> ResolveAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytalePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a Hytale instance.", nameof(subject));
        var instance = await _game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        if (await IsRunningAsync(instance.Id, ct).ConfigureAwait(false))
        {
            throw new HytaleException(
                $"Hytale instance '{instance.Name}' is already running. Close it before starting "
                + "another session in the same instance.");
        }

        var executable = HytaleLayout.ClientExecutable(instance.GameDirectory);
        if (!File.Exists(executable))
        {
            throw new HytaleException(
                $"Hytale's client was not found at '{executable}'. Run: rl hytale install "
                + "--allow-download (or install it with the official launcher), then retry.");
        }
        if (!Directory.Exists(instance.GameDirectory))
        {
            throw new HytaleException(
                $"Hytale instance '{instance.Name}' points at missing game directory "
                + $"'{instance.GameDirectory}'.");
        }

        var online = !request.Offline;
        string name;
        string uuid;
        string? accountId = null;
        string? profileId = null;
        if (online)
        {
            var account = await ResolveAccountAsync(request, ct).ConfigureAwait(false);
            var profile = account.ProfileId
                ?? (account.Profiles is not null
                    && account.Profiles.TryGetValue("hytale:uuid", out var value)
                        ? value
                        : null);
            if (string.IsNullOrWhiteSpace(profile))
            {
                throw new HytaleException(
                    $"Hytale account '{account.Username}' has no game profile UUID. Sign in again: "
                    + "rl account login hytale");
            }
            name = account.Username;
            uuid = HytaleNames.Uuid(profile);
            accountId = account.Id;
        }
        else
        {
            var profile = await _game.ResolveProfileAsync(request.Identity?.Id, ct)
                .ConfigureAwait(false);
            name = profile.Name;
            uuid = profile.Uuid;
            profileId = profile.Id;
        }

        string? java;
        IReadOnlyList<string> extra;
        lock (_gate)
        {
            java = _java;
            extra = _arguments.ToArray();
        }
        java ??= await _game.JavaForAsync(instance, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(java) || !File.Exists(java))
        {
            throw new HytaleException(
                "Hytale needs a Java 25 runtime. Run: rl hytale java install --allow-download");
        }

        var arguments = new List<string>(14 + extra.Count)
        {
            "--app-dir",
            instance.GameDirectory,
            "--user-dir",
            instance.UserDataDirectory,
            "--java-exec",
            java,
            "--name",
            name,
            "--auth-mode",
            online ? "authenticated" : "offline",
            "--uuid",
            uuid,
        };
        if (online)
        {
            arguments.Add("--identity-token");
            arguments.Add(IdentityTokenPlaceholder);
            arguments.Add("--session-token");
            arguments.Add(SessionTokenPlaceholder);
        }
        arguments.AddRange(extra);
        return new HytaleLocalLaunch(
            executable,
            arguments,
            instance.GameDirectory,
            instance.UserDataDirectory,
            java,
            instance.Id,
            instance.Name,
            instance.Branch,
            instance.Build,
            profileId,
            online,
            accountId,
            instance.Environment);
    }

    private async Task<Account> ResolveAccountAsync(
        LaunchRequest request,
        CancellationToken ct)
    {
        if (_accounts is null || !_accounts.Available)
        {
            throw new HytaleException(
                "Online Hytale play needs the launcher account module and a Hytale sign-in. Run: "
                + "rl account login hytale");
        }

        if (request.Identity?.Mode == LaunchIdentityMode.Anonymous)
        {
            throw new HytaleException(
                "An online Hytale launch needs a named account; anonymous play is offline only.");
        }

        return request.Identity?.Mode == LaunchIdentityMode.Named
            ? await _accounts.ResolveAsync(request.Identity.Id, ct).ConfigureAwait(false)
            : await _accounts.SelectedAsync(ct).ConfigureAwait(false)
                ?? throw new HytaleException(
                    "No Hytale account is selected. Run: rl account login hytale, then "
                    + "rl account use NAME --for hytale");
    }
}

/// <summary>The exact invocation the supervisor receives: the client, its argument tokens, the
/// working directory, the user-data root and the Java 25 executable. Online launches carry secret
/// placeholders instead of token values.</summary>
public sealed record HytaleLocalLaunch(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingArea,
    string UserDataDirectory,
    string JavaExecutable,
    string? InstanceId = null,
    string? InstanceName = null,
    string? Branch = null,
    string? Build = null,
    string? ProfileId = null,
    bool Online = false,
    string? AccountId = null,
    IReadOnlyDictionary<string, string>? Environment = null);
