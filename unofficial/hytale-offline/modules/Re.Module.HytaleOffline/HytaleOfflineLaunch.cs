using Re.Abi;
using Re.Eco.Hytale;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline;

/// <summary>The unofficial launch path. It keeps the stock client, patches only its authentication
/// hosts when the caller consented, starts the loopback issuer and passes two local tokens through
/// the platform's normal secret placeholders.</summary>
internal sealed class HytaleOfflineLaunch : ILaunchable
{
    public const string IdentityTokenPlaceholder = "${re_hytale_offline_identity_token}";
    public const string SessionTokenPlaceholder = "${re_hytale_offline_session_token}";

    private readonly HytaleGame _game;
    private readonly HytaleOfflineTokens _tokens;
    private readonly HytaleOfflineCertificates _certificates;
    private readonly Func<bool> _isRunning;
    private readonly HytaleOfflineNode? _node;
    private readonly Lock _gate = new();
    private readonly string? _defaultAgentPath;
    private IReadOnlyList<string> _arguments = [];
    private string? _agentPath;
    private HytaleOfflineAuthServer? _server;

    public HytaleOfflineLaunch(
        HytaleGame game,
        HytaleOfflineTokens tokens,
        HytaleOfflineCertificates certificates,
        Func<bool>? isRunning = null,
        string? agentPath = null,
        HytaleOfflineNode? node = null)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
        _certificates = certificates ?? throw new ArgumentNullException(nameof(certificates));
        _isRunning = isRunning ?? HytaleProcess.IsRunning;
        _defaultAgentPath = string.IsNullOrWhiteSpace(agentPath)
            ? null
            : Path.GetFullPath(agentPath.Trim());
        _agentPath = _defaultAgentPath;
        _node = node;
    }

    /// <summary>Set by the command after the person approved changing the executable.</summary>
    public bool AcceptPatch { get; set; }

    /// <summary>Sets the extra client arguments for the next launch.</summary>
    public void SetArguments(IReadOnlyList<string>? arguments)
    {
        lock (_gate)
            _arguments = arguments?.ToArray() ?? [];
    }

    public HytaleOfflineTokens Tokens => _tokens;

    /// <summary>The optional DualAuth agent used by the singleplayer server JVM.</summary>
    public string? AgentPath
    {
        get
        {
            lock (_gate)
                return _agentPath;
        }
    }

    /// <summary>Sets or clears the optional server-auth agent for the next launch.</summary>
    public void SetAgent(string? agentPath)
    {
        lock (_gate)
        {
            _agentPath = string.IsNullOrWhiteSpace(agentPath)
                ? _defaultAgentPath
                : Path.GetFullPath(agentPath.Trim());
        }
    }

    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(subject.Kind, HytaleOfflinePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a local Hytale instance.");
        if (_isRunning())
        {
            throw new HytaleOfflineException(
                "Hytale is already running. Close it before starting another test session.");
        }

        var instance = await _game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var executable = HytaleLayout.ClientExecutable(instance.GameDirectory);
        if (!File.Exists(executable))
        {
            throw new HytaleOfflineException(
                $"Hytale's client was not found at '{executable}'. Install it with the official "
                + "launcher or point an instance at an existing game tree first.");
        }

        var profile = request.Identity?.Mode == LaunchIdentityMode.Named
            ? await _game.ResolveProfileAsync(request.Identity.Id, ct).ConfigureAwait(false)
            : await _game.ResolveProfileAsync(null, ct).ConfigureAwait(false);
        var java = await _game.JavaForAsync(instance, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(java) || !File.Exists(java))
        {
            throw new HytaleOfflineException(
                "Hytale needs a Java 25 runtime. Run: rl hytale java install --allow-download");
        }

        IReadOnlyList<string> extra;
        string? agent;
        lock (_gate)
        {
            extra = _arguments.ToArray();
            agent = _agentPath;
        }
        if (agent is not null)
        {
            if (!File.Exists(agent))
                throw new HytaleOfflineException(
                    $"The configured Hytale server-auth agent was not found at '{agent}'.");
            if (!LooksLikeJar(agent))
            {
                throw new HytaleOfflineException(
                    $"The configured Hytale server-auth agent '{agent}' is not a JAR (ZIP) file.");
            }
        }
        var patch = HytaleClientPatch.Inspect(executable, _tokens.Port);
        var arguments = new List<string>(18 + extra.Count)
        {
            "--app-dir", instance.GameDirectory,
            "--user-dir", instance.UserDataDirectory,
            "--java-exec", java,
            "--name", profile.Name,
            "--auth-mode", "authenticated",
            "--uuid", profile.Uuid,
            "--identity-token", IdentityTokenPlaceholder,
            "--session-token", SessionTokenPlaceholder,
        };
        arguments.AddRange(extra);

        return new LaunchDescription(
            executable,
            arguments,
            instance.GameDirectory,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            ProcessOwnership.Platform,
            Caveat(patch, AcceptPatch),
            Play: new PlayDescriptor(
                "eco:hytale-offline",
                "Hytale (local test)",
                instance.Id,
                instance.Name,
                profile.Id,
                instance.Build,
                instance.Branch))
        {
            Environment = EnvironmentFor(instance.GameDirectory, agent),
        };
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(starter);

        var instance = await _game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var executable = HytaleLayout.ClientExecutable(instance.GameDirectory);
        if (!string.Equals(approved.Executable, executable, StringComparison.Ordinal))
        {
            throw new HytaleOfflineException(
                "The Hytale instance changed after the preview. Run the command again.");
        }

        if (!approved.Secrets.ContainsKey(IdentityTokenPlaceholder)
            || !approved.Secrets.ContainsKey(SessionTokenPlaceholder))
        {
            throw new HytaleOfflineException(
                "The approved local-test launch is missing its session material. Run the command "
                + "again so both local tokens are approved.");
        }

        var state = HytaleClientPatch.Inspect(executable, _tokens.Port);
        if (!state.Patched && !AcceptPatch)
        {
            throw new HytaleOfflineException(
                "The local test session needs the stock client's authentication hosts rewritten. "
                + "Pass --accept-client-patch after reviewing the backup path, or run "
                + "rl hytale-offline patch --accept-client-patch first.");
        }
        if (!state.Patched && !AcceptPatch)
        {
            throw new HytaleOfflineException(
                "The client patch was not approved for this launch.");
        }
        // Verify or apply the patch; an existing marker with a replaced binary is repaired, and a
        // stale marker refuses instead of launching an unpatched client.
        HytaleClientPatch.Patch(executable, _tokens.Port);
        await HytaleOfflineMacSignature.SignAsync(executable, ct: ct).ConfigureAwait(false);

        var externalNode = _node is not null
            && await _node.IsRunningAsync(ct).ConfigureAwait(false);
        if (!externalNode)
        {
            if (_server is not null)
            {
                throw new HytaleOfflineException(
                    "The local Hytale authentication server is already running.");
            }

            _server = new HytaleOfflineAuthServer(_tokens, _certificates);
            try
            {
                await _server.StartAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await _server.DisposeAsync().ConfigureAwait(false);
                _server = null;
                throw;
            }
        }

        try
        {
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
        finally
        {
            if (_server is not null)
            {
                await _server.DisposeAsync().ConfigureAwait(false);
                _server = null;
            }
        }
    }

    private Dictionary<string, string> EnvironmentFor(string gameDirectory, string? agent)
    {
        var existingJava = Environment.GetEnvironmentVariable("JAVA_TOOL_OPTIONS");
        var javaOptions = string.IsNullOrWhiteSpace(existingJava)
            ? _certificates.JavaTrustOptions
            : _certificates.JavaTrustOptions + " " + existingJava;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["SSL_CERT_FILE"] = _certificates.CaPemPath,
            ["JAVA_TOOL_OPTIONS"] = javaOptions,
        };
        if (agent is not null)
        {
            environment["JAVA_TOOL_OPTIONS"] = $"-javaagent:\"{agent}\" " + javaOptions;
            environment["HYTALE_AUTH_DOMAIN"] = _tokens.Issuer[8..];
            environment["HYTALE_TRUST_ALL_ISSUERS"] = "true";
            environment["HYTALE_TRUST_OFFICIAL"] = "true";
        }
        if (!OperatingSystem.IsLinux())
            return environment;
        var clientDirectory = Path.Combine(gameDirectory, "Client");
        var existing = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        environment["LD_LIBRARY_PATH"] = string.IsNullOrWhiteSpace(existing)
            ? clientDirectory
            : clientDirectory + ":" + existing;
        return environment;
    }

    private static bool LooksLikeJar(string path)
    {
        try
        {
            Span<byte> signature = stackalloc byte[4];
            using var stream = File.OpenRead(path);
            return stream.Read(signature) == 4
                && signature[0] == 0x50
                && signature[1] == 0x4b
                && signature[2] is 0x03 or 0x05 or 0x07;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string Caveat(HytaleClientPatchState patch, bool acceptPatch)
    {
        var state = patch.Patched
            ? "The client is patched; its original is at " + patch.BackupPath + "."
            : acceptPatch
                ? "The client will be patched before this launch; its original is at "
                    + patch.BackupPath + "."
                : "The client is not patched yet; --accept-client-patch is required before launch.";
        return "UNOFFICIAL Hytale local test session. The stock client's authentication hosts are "
            + "rewritten to a loopback HTTPS server that mints local Ed25519 tokens. No official "
            + "account is used and official servers are not supported. " + state
            + " Restore with: rl hytale-offline restore --accept-client-restore. "
            + "Only run game files you are allowed to use.";
    }
}
