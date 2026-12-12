using System.Globalization;
using Re.Abi;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline;

internal sealed class HytaleOfflineOperations(
    HytaleGame game,
    HytaleOfflineLaunch launch,
    LaunchWorkflow? workflow,
    HytaleOfflineCertificates? certificates = null,
    HytaleOfflineNode? node = null,
    DaemonGateway? daemon = null,
    HytaleOfflineNativeTrust? trust = null) : IHytaleOfflineOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("hytale-offline.play", HytaleOfflinePlayInput value) =>
                    await PlayAsync(value, ct).ConfigureAwait(false),
                ("hytale-offline.status", HytaleOfflineStatusInput value) =>
                    await StatusAsync(value, ct).ConfigureAwait(false),
                ("hytale-offline.patch", HytaleOfflinePatchInput value) =>
                    await PatchAsync(value, ct).ConfigureAwait(false),
                ("hytale-offline.restore", HytaleOfflineRestoreInput value) =>
                    await RestoreAsync(value, ct).ConfigureAwait(false),
                ("hytale-offline.node.start", HytaleOfflineNodeStartInput) =>
                    await NodeStartAsync(ct).ConfigureAwait(false),
                ("hytale-offline.node.status", HytaleOfflineNodeStatusInput) =>
                    await NodeStatusAsync(ct).ConfigureAwait(false),
                ("hytale-offline.node.stop", HytaleOfflineNodeStopInput) =>
                    await NodeStopAsync(ct).ConfigureAwait(false),
                ("hytale-offline.node.run", HytaleOfflineNodeRunInput) =>
                    await NodeRunAsync(ct).ConfigureAwait(false),
                ("hytale-offline.trust.status", HytaleOfflineTrustStatusInput) =>
                    await TrustStatusAsync(ct).ConfigureAwait(false),
                ("hytale-offline.trust.install", HytaleOfflineTrustInstallInput value) =>
                    await TrustInstallAsync(value, ct).ConfigureAwait(false),
                ("hytale-offline.trust.remove", HytaleOfflineTrustRemoveInput value) =>
                    await TrustRemoveAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Hytale local-test operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> PlayAsync(
        HytaleOfflinePlayInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var profile = await game.ResolveProfileAsync(input.Profile, ct).ConfigureAwait(false);
        var client = HytaleLayout.ClientExecutable(instance.GameDirectory);
        var patch = HytaleClientPatch.Inspect(client, launch.Tokens.Port);

        if (input.AllowLaunch && !patch.Patched && !input.AcceptClientPatch)
        {
            return Refused(
                "hytale-offline.patch-consent",
                "The local test session needs the stock client's authentication hosts rewritten. "
                + "Pass --accept-client-patch after reviewing the backup path.",
                "rl hytale-offline patch --accept-client-patch");
        }

        if (input.AllowLaunch)
        {
            var java = await game.JavaForAsync(instance, ct).ConfigureAwait(false);
            var info = await game.Java.InspectAsync(java, ct).ConfigureAwait(false);
            if (!info.Compatible)
            {
                return ProductCommandResult.Failure(
                    $"Hytale needs Java 25 or newer; {info.Detail ?? "no usable Java was found"}. "
                    + "Run: rl hytale java install --allow-download");
            }
        }

        if (workflow is null)
        {
            return Refused(
                "hytale-offline.launch-unavailable",
                "The platform launch workflow is not available in this build.");
        }

        launch.AcceptPatch = input.AcceptClientPatch;
        launch.SetArguments(HytaleArguments.Split(input.Args));
        if (!string.IsNullOrWhiteSpace(input.Agent))
            launch.SetAgent(input.Agent);
        LocalSecretVault? vault = null;
        try
        {
            IReadOnlyList<LaunchSecretMaterial> materials = [];
            if (input.AllowLaunch)
            {
                vault = new LocalSecretVault();
                var session = launch.Tokens.CreateSession(profile.Uuid, profile.Name);
                var identity = await vault.StoreAsync(session.IdentityToken, ct)
                    .ConfigureAwait(false);
                var sessionToken = await vault.StoreAsync(session.SessionToken, ct)
                    .ConfigureAwait(false);
                materials =
                [
                    new LaunchSecretMaterial(
                        new PluginId("hytale-offline"),
                        vault,
                        identity,
                        HytaleOfflineLaunch.IdentityTokenPlaceholder,
                        session.ExpiresAt),
                    new LaunchSecretMaterial(
                        new PluginId("hytale-offline"),
                        vault,
                        sessionToken,
                        HytaleOfflineLaunch.SessionTokenPlaceholder,
                        session.ExpiresAt),
                ];
            }

            var result = await workflow.LaunchAsync(
                new ApplicationLaunchRequest(
                    new LaunchTarget(instance.Id, HytaleOfflinePlugin.Kind),
                    Identity: LaunchIdentity.Named(profile.Id),
                    AllowLaunch: input.AllowLaunch,
                    Offline: false),
                materials,
                ct).ConfigureAwait(false);

            var description = result.Preview?.Description;
            var fields = new List<ResultField>
            {
                new("Instance", $"{instance.Name} ({instance.Id})"),
                new("Profile", $"{profile.Name} ({profile.Uuid})"),
                new("Session", "local test"),
                new(
                    "Patch",
                    patch.Patched
                        ? "patched"
                        : input.AcceptClientPatch && input.AllowLaunch && result.Started
                            ? "patched (this launch)"
                            : "not patched"),
                new("Launch", result.Approved ? "approved" : "preview"),
                new("Command",
                    description is null ? "not described" : Render(description)),
            };
            if (result.Started)
                fields.Add(new ResultField("Started", "yes"));
            if (result.ExitCode is { } exit)
            {
                fields.Add(new ResultField(
                    "Exit code",
                    exit.ToString(CultureInfo.InvariantCulture)));
            }
            if (result.Refusal is { } refusal)
            {
                fields.Add(new ResultField("Error code", refusal.Code));
                fields.Add(new ResultField("Refusal", refusal.Message));
            }
            if (result.Error is { } error)
                fields.Add(new ResultField("Error", error));
            if (result.Diagnostics is { } diagnostics)
                fields.Add(new ResultField("Diagnostics", diagnostics));
            fields.Add(new ResultField(
                "Caveat",
                result.Caveat ?? description?.Caveat ?? "no caveat"));
            if (!result.Approved)
                fields.Add(new ResultField("Consent", result.Consent));
            fields.Add(new ResultField(
                "Next",
                result.Refusal?.Next
                    ?? (result.Approved
                        ? "rl hytale-offline status"
                        : "rl hytale-offline play --allow-launch --accept-client-patch")));

            var command = new ProductCommandResult(result.Succeeded, fields);
            return result.Refusal is { } launchRefusal
                ? command with
                {
                    Error = new ProductError(
                        launchRefusal.Code,
                        launchRefusal.Message,
                        launchRefusal.Next),
                }
                : command;
        }
        finally
        {
            launch.AcceptPatch = false;
            launch.SetArguments(null);
            launch.SetAgent(null);
            vault?.Dispose();
        }
    }

    private async Task<ProductCommandResult> StatusAsync(
        HytaleOfflineStatusInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var client = HytaleLayout.ClientExecutable(instance.GameDirectory);
        var patch = HytaleClientPatch.Inspect(client, launch.Tokens.Port);
        var java = await game.JavaForAsync(instance, ct).ConfigureAwait(false);
        HytaleProfile? current = null;
        try
        {
            current = await game.ResolveProfileAsync(null, ct).ConfigureAwait(false);
        }
        catch (HytaleException)
        {
        }
        var trustState = trust is null ? null : await trust.StatusAsync(ct).ConfigureAwait(false);
        var next = !File.Exists(client)
            ? "rl hytale install --allow-download"
            : current is null
                ? "rl hytale setup --name NAME"
                : patch.Patched
                    ? "rl hytale-offline play --allow-launch"
                    : "rl hytale-offline patch --accept-client-patch";
        return new ProductCommandResult(
            true,
            [
                new ResultField("Instance", $"{instance.Name} ({instance.Id})"),
                new ResultField("Client", DisplayText.Home(client)),
                new ResultField("Patch", patch.Patched ? "patched" : "not patched"),
                new ResultField("Backup", DisplayText.Home(patch.BackupPath)),
                new ResultField("Flag", DisplayText.Home(patch.FlagPath)),
                new ResultField("Java", DisplayText.Home(java ?? "not found")),
                new ResultField(
                    "Profile",
                    current is null ? "none" : $"{current.Name} ({current.Uuid})"),
                new ResultField("Port", launch.Tokens.Port.ToString(CultureInfo.InvariantCulture)),
                new ResultField(
                    "Endpoint",
                    HytaleClientPatch.TargetDomain(launch.Tokens.Port)),
                new ResultField("Issuer", launch.Tokens.Issuer),
                new ResultField(
                    "Certificate",
                    certificates is null
                        ? "not available"
                        : $"{certificates.ServerThumbprint}; expires "
                            + certificates.ServerNotAfter.ToString("u", CultureInfo.InvariantCulture)),
                new ResultField(
                    "Trust",
                    trustState?.Detail
                        ?? (OperatingSystem.IsLinux()
                            ? "Linux CA bundle + Java PKCS#12 trust store"
                            : "Java PKCS#12 trust store; native OS trust is not installed")),
                new ResultField(
                    "Auth data",
                    certificates is null ? "not available" : DisplayText.Home(certificates.Root)),
                new ResultField(
                    "Agent",
                    launch.AgentPath is null ? "not configured" : DisplayText.Home(launch.AgentPath)),
                new ResultField("Next", next),
                new ResultField(
                    "Caveat",
                    "Unofficial local test path. It patches the stock client's authentication "
                    + "hosts and mints local tokens; official servers are not supported."),
            ]);
    }

    private async Task<ProductCommandResult> PatchAsync(
        HytaleOfflinePatchInput input,
        CancellationToken ct)
    {
        if (!input.AcceptClientPatch)
        {
            return Refused(
                "hytale-offline.patch-consent",
                "Patching the client rewrites its authentication hosts. Pass "
                + "--accept-client-patch to continue.",
                "rl hytale-offline patch --accept-client-patch");
        }

        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        if (await game.IsInstanceRunningAsync(instance.Id, ct).ConfigureAwait(false))
        {
            return ProductCommandResult.Failure(
                $"Close the running Hytale instance '{instance.Name}' before patching its client.");
        }
        var client = HytaleLayout.ClientExecutable(instance.GameDirectory);
        var result = HytaleClientPatch.Patch(client, launch.Tokens.Port);
        await HytaleOfflineMacSignature.SignAsync(client, ct: ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Client", DisplayText.Home(client)),
                new ResultField("Patch", result.AlreadyPatched ? "already patched" : "patched"),
                new ResultField(
                    "Replacements",
                    result.Replacements.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Backup", DisplayText.Home(result.BackupPath)),
                new ResultField("Next", "rl hytale-offline play --allow-launch"),
            ]);
    }

    private async Task<ProductCommandResult> RestoreAsync(
        HytaleOfflineRestoreInput input,
        CancellationToken ct)
    {
        if (!input.AcceptClientRestore)
        {
            return Refused(
                "hytale-offline.restore-consent",
                "Restoring copies the original client over the executable. Pass "
                + "--accept-client-restore to continue.",
                "rl hytale-offline restore --accept-client-restore");
        }

        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        if (await game.IsInstanceRunningAsync(instance.Id, ct).ConfigureAwait(false))
        {
            return ProductCommandResult.Failure(
                $"Close the running Hytale instance '{instance.Name}' before restoring its client.");
        }
        var client = HytaleLayout.ClientExecutable(instance.GameDirectory);
        var restored = HytaleClientPatch.Restore(client);
        if (restored)
            await HytaleOfflineMacSignature.SignAsync(client, ct: ct).ConfigureAwait(false);
        return restored
            ? new ProductCommandResult(
                true,
                [
                    new ResultField("Client", DisplayText.Home(client)),
                    new ResultField("Restored", "yes"),
                    new ResultField("Next", "rl hytale-offline status"),
                ])
            : ProductCommandResult.Failure(
                $"No local-test backup exists for '{client}'. Nothing was restored.");
    }

    private async Task<ProductCommandResult> NodeStartAsync(CancellationToken ct)
    {
        if (node is null)
            return ProductCommandResult.Failure(
                "The local Hytale node is not available in this build.");
        if (await node.IsRunningAsync(ct).ConfigureAwait(false))
        {
            return Refused(
                "hytale-offline.node.running",
                "The local Hytale node is already running.",
                "rl hytale-offline node status");
        }
        if (await DaemonBackground.UnavailableAsync(daemon, ct).ConfigureAwait(false)
            is { } unavailable)
        {
            return unavailable;
        }

        var submitted = await DaemonBackground.SubmitCommandAsync(
            daemon!,
            ["hytale-offline", "node", "run"],
            "node:hytale-offline",
            TimeSpan.FromHours(24),
            ct).ConfigureAwait(false);
        if (!submitted.Succeeded)
            return submitted;

        for (var attempt = 0; attempt < 75; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (await node.IsRunningAsync(ct).ConfigureAwait(false))
            {
                var state = node.ReadState();
                return new ProductCommandResult(
                    true,
                    [
                        new ResultField("Node", "running"),
                        new ResultField(
                            "Endpoint",
                            state is null
                                ? "unknown"
                                : $"https://127.0.0.1:{state.Port}"),
                        new ResultField("Operation", "node:hytale-offline"),
                        new ResultField(
                            "Started",
                            state?.StartedAtUtc.ToString("u", CultureInfo.InvariantCulture)
                                ?? "unknown"),
                        new ResultField("Next", "rl hytale-offline node status"),
                    ]);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), ct).ConfigureAwait(false);
        }

        return Refused(
            "hytale-offline.node.start-timeout",
            "The daemon accepted the node command, but the node did not answer within 15 seconds. "
            + "Attach to the operation or read the node state file.",
            "rl attach node:hytale-offline");
    }

    private async Task<ProductCommandResult> NodeStatusAsync(CancellationToken ct)
    {
        if (node is null)
            return ProductCommandResult.Failure(
                "The local Hytale node is not available in this build.");
        var state = node.ReadState();
        var running = await node.IsRunningAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Node", running ? "running" : state is null ? "stopped" : "not answering"),
            new("State", DisplayText.Home(node.StatePath)),
            new("Control", DisplayText.Home(node.SecretPath)),
        };
        if (state is not null)
        {
            fields.Add(new ResultField(
                "Endpoint",
                $"https://127.0.0.1:{state.Port}"));
            fields.Add(new ResultField(
                "Pid",
                state.ProcessId.ToString(CultureInfo.InvariantCulture)));
            fields.Add(new ResultField(
                "Started",
                state.StartedAtUtc.ToString("u", CultureInfo.InvariantCulture)));
        }
        fields.Add(new ResultField(
            "Next",
            running
                ? "rl hytale-offline play --allow-launch"
                : "rl hytale-offline node start"));
        return new ProductCommandResult(true, fields);
    }

    private async Task<ProductCommandResult> NodeStopAsync(CancellationToken ct)
    {
        if (node is null)
            return ProductCommandResult.Failure(
                "The local Hytale node is not available in this build.");
        var result = await node.StopAsync(ct).ConfigureAwait(false);
        if (!result.Ok)
        {
            return Refused(
                "hytale-offline.node.not-running",
                result.Detail,
                "rl hytale-offline node status");
        }
        return new ProductCommandResult(
            true,
            [
                new ResultField("Node", "stopped"),
                new ResultField("Detail", result.Detail),
                new ResultField("Next", "rl hytale-offline node status"),
            ]);
    }

    private async Task<ProductCommandResult> TrustStatusAsync(CancellationToken ct)
    {
        if (trust is null)
            return ProductCommandResult.Failure(
                "Native trust is not available in this build.");
        var state = await trust.StatusAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Platform", state.Host.ToString()),
                new ResultField("Supported", state.Supported ? "yes" : "no"),
                new ResultField("Installed", state.Installed ? "yes" : "no"),
                new ResultField("Detail", state.Detail),
                new ResultField(
                    "Certificate",
                    certificates is null ? "not available" : DisplayText.Home(certificates.CaPemPath)),
                new ResultField(
                    "Next",
                    state.Installed
                        ? "rl hytale-offline trust remove --yes"
                        : "rl hytale-offline trust install --yes"),
            ]);
    }

    private async Task<ProductCommandResult> TrustInstallAsync(
        HytaleOfflineTrustInstallInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return Refused(
                "hytale-offline.trust-consent",
                "Changing the current user's trust store needs --yes.",
                "rl hytale-offline trust install --yes");
        }
        if (trust is null)
            return ProductCommandResult.Failure(
                "Native trust is not available in this build.");
        var state = await trust.InstallAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Platform", state.Host.ToString()),
                new ResultField("Installed", state.Installed ? "yes" : "no"),
                new ResultField("Detail", state.Detail),
                new ResultField("Next", "rl hytale-offline status"),
            ]);
    }

    private async Task<ProductCommandResult> TrustRemoveAsync(
        HytaleOfflineTrustRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return Refused(
                "hytale-offline.trust-consent",
                "Changing the current user's trust store needs --yes.",
                "rl hytale-offline trust remove --yes");
        }
        if (trust is null)
            return ProductCommandResult.Failure(
                "Native trust is not available in this build.");
        var state = await trust.RemoveAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Platform", state.Host.ToString()),
                new ResultField("Installed", state.Installed ? "yes" : "no"),
                new ResultField("Detail", state.Detail),
                new ResultField("Next", "rl hytale-offline trust status"),
            ]);
    }

    private async Task<ProductCommandResult> NodeRunAsync(CancellationToken ct)
    {
        if (node is null)
            return ProductCommandResult.Failure(
                "The local Hytale node is not available in this build.");
        await node.RunAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(true, [new ResultField("Node", "stopped")]);
    }

    private static ProductCommandResult Refused(
        string code,
        string message,
        string? next = null) =>
        new(false, [new ResultField("Error code", code), new ResultField("Error", message)])
        {
            Error = new ProductError(code, message, next),
        };

    private static string Render(LaunchDescription description) =>
        string.Join(
            ' ',
            new[] { Quote(description.Executable) }.Concat(description.Arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Length > 0 && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '/' or '\\' or '.' or '-' or '_' or ':' or '=' or '@' or '+')
            ? value
            : "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
}

internal sealed class LocalSecretVault : ISecretVault, IDisposable
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private int _next;

    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        var reference = new SecretRef($"hytale-offline:{++_next}");
        _values[reference.Value] = value;
        return Task.FromResult(reference);
    }

    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(use);
        if (!_values.TryGetValue(reference.Value, out var value))
            throw new InvalidOperationException("The local secret is unavailable.");
        return use(value);
    }

    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
    {
        _values.Remove(reference.Value);
        return Task.CompletedTask;
    }

    public void Dispose() => _values.Clear();
}
