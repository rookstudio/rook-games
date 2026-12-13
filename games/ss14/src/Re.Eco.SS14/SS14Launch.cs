using System.Globalization;
using Re.Abi;
using Re.Accounts;
using Re.GameKit;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.SS14;

/// <summary>The one launch path for a live server or a local bundle. It describes the exact engine
/// invocation, the content/engine environment and the non-secret environment; the auth token is a
/// one-operation secret placeholder injected by the platform's launch workflow.</summary>
public sealed class SS14Launch(SS14Game game) : ILaunchable
{
    /// <summary>The environment placeholder the account projection fills at process start.</summary>
    public const string AccessTokenPlaceholder = "${re_ss14_access_token}";

    /// <summary>The anonymous display name the upstream launcher uses when no account exists.</summary>
    public const string AnonymousName = "JoeGenero";

    private readonly SS14Game _game = game ?? throw new ArgumentNullException(nameof(game));
    private readonly SemaphoreSlim _launchGate = new(1, 1);

    /// <summary>Records the engine-supplied reason for the next planned redial session. It travels
    /// into the session environment so the successor writes it to its log.</summary>
    public void SetRedialReason(string? reason) => _game.SetRedialReason(reason);

    private string? TakeRedialReason() => _game.TakeRedialReason();

    /// <summary>What the launcher cannot promise about a server fork's content.</summary>
    public const string Caveat =
        "SS14 runs the engine and content release the server publishes. The launcher verifies the "
        + "published SHA-256 and Ed25519 signature before loading an engine, but server-authored "
        + "content is not sandboxed: install and connect only to servers you trust.";

    /// <summary>Builds the exact launch plan for one subject. Downloads are performed only when
    /// <paramref name="allowDownload"/> is set; a plan is otherwise built from the cache.</summary>
    public async Task<SS14LaunchPlan> PlanAsync(
        string subject,
        LaunchIdentity? identity,
        string? extraArguments = null,
        bool allowDownload = false,
        IProgress<SS14Progress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        var state = await _game.State.ReadAsync(ct).ConfigureAwait(false);
        var reason = TakeRedialReason();
        if (subject.StartsWith(SS14Kinds.BundlePrefix, StringComparison.Ordinal))
        {
            return await PlanBundleAsync(
                subject[SS14Kinds.BundlePrefix.Length..],
                identity,
                Merge(extraArguments, state.ExtraArguments),
                allowDownload,
                progress,
                reason,
                ct).ConfigureAwait(false);
        }
        return await PlanServerAsync(
            subject,
            identity,
            Merge(extraArguments, state.ExtraArguments),
            allowDownload,
            progress,
            reason,
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var plan = await ResolveAsync(subject, request, ct).ConfigureAwait(false);
        return new LaunchDescription(
            plan.Executable,
            plan.Arguments,
            plan.WorkingArea,
            new Dictionary<string, string>(StringComparer.Ordinal),
            plan.Secrets,
            ProcessOwnership.Platform,
            plan.Caveat,
            Play: new PlayDescriptor(
                "eco:ss14",
                "Space Station 14",
                subject.Id,
                subject.Id,
                request.Identity?.Id,
                NativeRichPresence: true))
        {
            Environment = plan.Environment,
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
        if (!string.Equals(subject.Kind, SS14Kinds.Server, StringComparison.Ordinal)
            && !string.Equals(subject.Kind, SS14Kinds.Bundle, StringComparison.Ordinal))
        {
            throw new SS14Exception(
                "ss14.subject-kind",
                $"'{subject.Kind}' is not an SS14 session subject.");
        }
        if (!await _launchGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            throw new SS14Exception(
                "ss14.launch-busy",
                "Another SS14 session is already starting or running. Close it first.");
        }
        FileStream? processLock = null;
        try
        {
            try
            {
                Directory.CreateDirectory(_game.Root);
                processLock = new FileStream(
                    Path.Combine(_game.Root, "launch.lock"),
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None);
            }
            catch (IOException)
            {
                throw new SS14Exception(
                    "ss14.launch-busy",
                    "Another launcher process is already running an SS14 session.");
            }
            // The approved description is the exact process the platform previewed and the person
            // consented to. Start it verbatim: re-planning here would make a network or cache read
            // part of the start path and could silently diverge from what was approved.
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
            return await starter.StartAsync(spec, ct).ConfigureAwait(false);
        }
        finally
        {
            processLock?.Dispose();
            _launchGate.Release();
        }
    }

    private async Task<SS14LaunchPlan> ResolveAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, SS14Kinds.Server, StringComparison.Ordinal)
            && !string.Equals(subject.Kind, SS14Kinds.Bundle, StringComparison.Ordinal))
        {
            throw new SS14Exception(
                "ss14.subject-kind",
                $"'{subject.Kind}' is not an SS14 session subject.");
        }
        var subjectId = string.Equals(subject.Kind, SS14Kinds.Bundle, StringComparison.Ordinal)
            && !subject.Id.StartsWith(SS14Kinds.BundlePrefix, StringComparison.Ordinal)
                ? SS14Kinds.BundlePrefix + subject.Id
                : subject.Id;
        return await PlanAsync(
            subjectId,
            request.Identity,
            extraArguments: null,
            allowDownload: false,
            progress: null,
            ct).ConfigureAwait(false);
    }

    private async Task<SS14LaunchPlan> PlanServerAsync(
        string address,
        LaunchIdentity? identity,
        IReadOnlyList<string> extraArguments,
        bool allowDownload,
        IProgress<SS14Progress>? progress,
        string? redialReason,
        CancellationToken ct)
    {
        var parsed = SS14Uris.Parse(address);
        var info = await _game.ResolveServerAsync(parsed.Value, ct: ct).ConfigureAwait(false);
        var environment = await _game.EnsureServerEnvironmentAsync(
            info, allowDownload, progress, ct).ConfigureAwait(false);
        var account = await ResolveAccountAsync(info, identity, ct).ConfigureAwait(false);
        if (info.RequiresAuth && account is null)
        {
            throw new SS14Exception(
                "ss14.auth-required",
                $"'{parsed.Value}' requires an SS14 account. Sign in with "
                + "'rl ss14 account add --username NAME', or select one with "
                + "'rl ss14 account use ACCOUNT'.")
            {
                Next = "rl ss14 account add --username NAME",
            };
        }
        var install = _game.Engines.ListInstalled().FirstOrDefault(item => string.Equals(
            item.Version, environment.EngineVersion, StringComparison.Ordinal));
        if (install is null || !install.Present)
        {
            throw new SS14Exception(
                "ss14.engine-missing",
                $"Robust engine {environment.EngineVersion} is not installed.")
            {
                Next = $"rl ss14 engine install {environment.EngineVersion} --allow-download",
            };
        }

        var arguments = EngineArguments(
            info,
            parsed,
            account,
            bundle: false,
            extraArguments);
        var run = ClientRun(environment, install, arguments);
        var invocation = _game.ClientHost.Describe(
            run,
            Environment.ProcessPath ?? "rl");
        var env = new Dictionary<string, string>(
            invocation.Environment, StringComparer.Ordinal);
        AddModuleEnvironment(env, environment);
        if (account is not null && info.AcceptsAuth)
        {
            if (string.IsNullOrWhiteSpace(info.Auth?.PublicKey))
            {
                throw new SS14Exception(
                    "ss14.server-no-public-key",
                    "The server accepts SS14 auth but does not publish its auth public key.");
            }
            env["ROBUST_AUTH_TOKEN"] = AccessTokenPlaceholder;
            env["ROBUST_AUTH_USERID"] = account.ProfileId
                ?? throw new SS14Exception(
                    "ss14.account-no-user-id",
                    $"Account '{account.Username}' has no SS14 user id.");
            env["ROBUST_AUTH_PUBKEY"] = info.Auth!.PublicKey!;
            env["ROBUST_AUTH_SERVER"] = _game.Auth.ServerUrl;
        }
        AddRedialIdentity(env, identity, account, redialReason);
        return new SS14LaunchPlan(
            SS14LaunchKind.Server,
            parsed.Value,
            parsed.Value,
            string.IsNullOrWhiteSpace(info.Name) ? null : info.Name,
            invocation.Executable,
            invocation.Arguments,
            _game.Root,
            env,
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            Caveat,
            environment)
        {
            EngineArguments = arguments,
        };
    }

    private async Task<SS14LaunchPlan> PlanBundleAsync(
        string path,
        LaunchIdentity? identity,
        IReadOnlyList<string> extraArguments,
        bool allowDownload,
        IProgress<SS14Progress>? progress,
        string? redialReason,
        CancellationToken ct)
    {
        var inspection = await SS14Bundles.InspectAsync(path, ct).ConfigureAwait(false);
        var (prepared, environment) = await _game.EnsureBundleEnvironmentAsync(
            inspection, allowDownload, progress, ct).ConfigureAwait(false);
        var install = _game.Engines.ListInstalled().FirstOrDefault(item => string.Equals(
            item.Version, prepared.EngineVersion, StringComparison.Ordinal));
        if (install is null || !install.Present)
        {
            throw new SS14Exception(
                "ss14.engine-missing",
                $"Robust engine {prepared.EngineVersion} is not installed.")
            {
                Next = $"rl ss14 engine install {prepared.EngineVersion} --allow-download",
            };
        }
        Account? account = null;
        if (_game.Accounts is not null && identity?.Mode != LaunchIdentityMode.Anonymous)
        {
            try
            {
                account = identity?.Mode == LaunchIdentityMode.Named
                    ? await _game.Accounts.ResolveAsync(identity.Id!, ct).ConfigureAwait(false)
                    : await _game.Accounts.SelectedAsync(ct).ConfigureAwait(false);
            }
            catch (SS14Exception)
            {
                account = null;
            }
        }
        var arguments = new List<string>
        {
            "--username", account?.Username ?? AnonymousName,
            "--cvar", "launch.launcher=true",
            "--cvar", "launch.content_bundle=true",
        };
        arguments.AddRange(extraArguments);
        var run = ClientRun(environment, install, arguments);
        var invocation = _game.ClientHost.Describe(
            run,
            Environment.ProcessPath ?? "rl");
        var env = new Dictionary<string, string>(
            invocation.Environment, StringComparer.Ordinal);
        AddModuleEnvironment(env, environment);
        if (prepared.Inspection.Metadata.ServerGc)
            env["DOTNET_gcServer"] = "1";
        AddRedialIdentity(env, identity, account, redialReason);
        return new SS14LaunchPlan(
            SS14LaunchKind.Bundle,
            SS14Kinds.BundlePrefix + inspection.Path,
            inspection.Path,
            System.IO.Path.GetFileName(inspection.Path),
            invocation.Executable,
            invocation.Arguments,
            _game.Root,
            env,
            new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            Caveat,
            environment)
        {
            EngineArguments = arguments,
        };
    }

    private async Task<Account?> ResolveAccountAsync(
        SS14ServerInfo info,
        LaunchIdentity? identity,
        CancellationToken ct)
    {
        if (!info.AcceptsAuth || _game.Accounts is null)
            return null;
        if (identity?.Mode == LaunchIdentityMode.Anonymous)
            return null;
        var named = identity?.Mode == LaunchIdentityMode.Named ? identity.Id : null;
        try
        {
            return string.IsNullOrWhiteSpace(named)
                ? await _game.Accounts.SelectedAsync(ct).ConfigureAwait(false)
                : await _game.Accounts.ResolveAsync(named, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is SS14Exception or AccountProviderException)
        {
            if (named is not null)
                throw;
            return null;
        }
    }

    private SS14ClientRun ClientRun(
        SS14ResolvedEnvironment environment,
        SS14EngineInstall install,
        IReadOnlyList<string> arguments)
    {
        var keyPem = _game.ClientHost.PublicKeyPem;
        return new SS14ClientRun(
            install.Path,
            install.Signature,
            keyPem,
            _game.Content.DatabasePath,
            environment.ContentVersion,
            environment.OverlayZip,
            arguments,
            System.IO.Path.Combine(
                _game.Root,
                "natives",
                Safe(environment.EngineVersion)));
    }

    private static List<string> EngineArguments(
        SS14ServerInfo info,
        SS14Address address,
        Account? account,
        bool bundle,
        IReadOnlyList<string> extraArguments)
    {
        var arguments = new List<string>
        {
            "--username", account?.Username ?? AnonymousName,
            "--cvar", "display.compat=false",
            "--cvar", "launch.launcher=true",
        };
        if (!bundle)
        {
            var connect = string.IsNullOrWhiteSpace(info.ConnectAddress)
                ? SS14Uris.ConnectUri(address).ToString()
                : info.ConnectAddress!.Trim();
            arguments.Add("--launcher");
            arguments.Add("--connect-address");
            arguments.Add(connect);
            arguments.Add("--ss14-address");
            arguments.Add(address.Value);
        }
        if (info.Build is { } build)
        {
            AddCvar("download_url", build.DownloadUrl);
            AddCvar("manifest_url", build.ManifestUrl);
            AddCvar("manifest_download_url", build.ManifestDownloadUrl);
            AddCvar("version", build.Version);
            AddCvar("fork_id", build.ForkId);
            AddCvar("hash", build.Hash);
            AddCvar("manifest_hash", build.ManifestHash);
            AddCvar("engine_version", build.EngineVersion);
        }
        arguments.AddRange(extraArguments);
        return arguments;

        void AddCvar(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            arguments.Add("--cvar");
            arguments.Add($"build.{name}={value}");
        }
    }

    /// <summary>Records the identity and reason a redial successor must preserve. The engine
    /// process inherits this environment, and <see cref="SS14Redial.SpawnPlay"/> reads it back.</summary>
    private static void AddRedialIdentity(
        IDictionary<string, string> environment,
        LaunchIdentity? identity,
        Account? account,
        string? redialReason)
    {
        if (identity?.Mode == LaunchIdentityMode.Anonymous)
            environment[SS14ClientHost.AnonymousVariable] = "1";
        else if (account is not null)
            environment[SS14ClientHost.AccountVariable] = account.Id;
        if (!string.IsNullOrWhiteSpace(redialReason))
            environment[SS14ClientHost.RedialReasonVariable] = redialReason;
    }

    private void AddModuleEnvironment(
        IDictionary<string, string> environment,
        SS14ResolvedEnvironment resolved)
    {
        foreach (var (name, version) in resolved.ModuleVersions)
        {
            var variable = "ROBUST_MODULE_" + name.ToUpperInvariant().Replace('.', '_');
            environment[variable] = _game.Engines.ModuleDirectory(name, version);
        }
    }

    private static IReadOnlyList<string> Merge(string? first, string? second)
    {
        var values = CommandLine.Split(first);
        return second is null
            ? values
            : [.. values, .. CommandLine.Split(second)];
    }

    private static string Safe(string value) => new(
        value.Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.'
            ? character
            : '-').ToArray());
}
