using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;

namespace Re.Module.HytaleOffline;

/// <summary>The unofficial Hytale test surface exposed to the product command layer.</summary>
public interface IHytaleOfflineOperations : IProductOperations;

/// <summary>Previews or starts the stock client with a local loopback session.</summary>
[Command("re.product/hytale-offline.play", Summary = "Launch Hytale with a local test session",
    Execution = CommandExecution.LongRunning,
    Description =
        "UNOFFICIAL. Describes the stock HytaleClient invocation by default. With --allow-launch "
        + "it patches the client's authentication hosts (unless already patched), starts a loopback "
        + "HTTPS identity provider, mints local Ed25519 tokens and waits for the client. No official "
        + "account is used. The original client is backed up and can be restored. Only use game "
        + "files you are allowed to run.",
    Examples = new[]
    {
        "rl hytale-offline status",
        "rl hytale-offline patch --accept-client-patch",
        "rl hytale-offline play --allow-launch --accept-client-patch",
        "rl hytale-offline play --profile Player --args \"-windowed\" --allow-launch "
            + "--accept-client-patch",
    })]
public sealed class HytaleOfflinePlayCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflinePlayInput>(
        service, "hytale-offline.play");

/// <summary>Input for the local test launch.</summary>
public sealed record HytaleOfflinePlayInput(
    [property: Option("--instance", help:
        "The Hytale instance id or name; defaults to the selected instance.")]
    string? Instance = null,
    [property: Option("--profile", help:
        "The local profile id or name used for the minted identity; defaults to the selected.")]
    string? Profile = null,
    [property: Option("--args", help:
        "Extra HytaleClient arguments, space-separated. Quote the whole value.")]
    string? Args = null,
    [property: Flag("--allow-launch", help: "Actually start the client; without it only preview.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--accept-client-patch", help:
        "Allow rewriting the stock client's authentication hosts. The original is backed up.",
        Effect = ParamEffect.Write)]
    bool AcceptClientPatch = false,
    [property: Option("--agent", help:
        "Optional compatible DualAuth agent JAR for the singleplayer server JVM.",
        Control = ParamControl.File)]
    string? Agent = null);

/// <summary>Shows the client, patch, Java and profile facts for one instance.</summary>
[Command("re.product/hytale-offline.status", Summary = "Show Hytale local-test status",
    Examples = new[] { "rl hytale-offline status" })]
public sealed class HytaleOfflineStatusCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineStatusInput>(
        service, "hytale-offline.status");

/// <summary>Input for the status read.</summary>
public sealed record HytaleOfflineStatusInput(
    [property: Option("--instance", help:
        "The Hytale instance id or name; defaults to the selected instance.")]
    string? Instance = null);

/// <summary>Applies the loopback endpoint patch explicitly.</summary>
[Command("re.product/hytale-offline.patch", Summary = "Patch Hytale for the local test server",
    Description =
        "Rewrites the stock client's authentication hosts to 127.0.0.1:8443. Copies the original "
        + "next to the executable and writes a patch marker. Requires --accept-client-patch.",
    Examples = new[] { "rl hytale-offline patch --accept-client-patch" })]
public sealed class HytaleOfflinePatchCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflinePatchInput>(
        service, "hytale-offline.patch");

/// <summary>Input for the explicit patch.</summary>
public sealed record HytaleOfflinePatchInput(
    [property: Option("--instance", help:
        "The Hytale instance id or name; defaults to the selected instance.")]
    string? Instance = null,
    [property: Flag("--accept-client-patch", help:
        "Allow rewriting the stock client's authentication hosts.",
        Effect = ParamEffect.Write)]
    bool AcceptClientPatch = false);

/// <summary>Restores the original client executable from the module's backup.</summary>
[Command("re.product/hytale-offline.restore", Summary = "Restore the original Hytale client",
    Description =
        "Copies the backup created by 'hytale-offline patch' over the client and removes the "
        + "module's patch marker. Requires --accept-client-restore.",
    Examples = new[] { "rl hytale-offline restore --accept-client-restore" })]
public sealed class HytaleOfflineRestoreCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineRestoreInput>(
        service, "hytale-offline.restore");

/// <summary>Input for the restore.</summary>
public sealed record HytaleOfflineRestoreInput(
    [property: Option("--instance", help:
        "The Hytale instance id or name; defaults to the selected instance.")]
    string? Instance = null,
    [property: Flag("--accept-client-restore", help:
        "Allow copying the module's original client backup over the executable.",
        Effect = ParamEffect.Write)]
    bool AcceptClientRestore = false);

/// <summary>Starts the loopback identity provider as a daemon-hosted node.</summary>
[Command("re.product/hytale-offline.node.start",
    Summary = "Start the out-of-process Hytale local-test node",
    Description =
        "Starts the loopback identity provider under the daemon so it outlives this CLI. A launch "
        + "then attaches to the node instead of starting a second listener. The node keeps its "
        + "signing key in the module data root and exposes a control endpoint protected by a "
        + "per-run secret.",
    Examples = new[] { "rl daemon start", "rl hytale-offline node start" })]
public sealed class HytaleOfflineNodeStartCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineNodeStartInput>(
        service, "hytale-offline.node.start");

/// <summary>Input for starting the node.</summary>
public sealed record HytaleOfflineNodeStartInput;

/// <summary>Shows whether the out-of-process node is answering.</summary>
[Command("re.product/hytale-offline.node.status",
    Summary = "Show the out-of-process Hytale local-test node",
    Examples = new[] { "rl hytale-offline node status" })]
public sealed class HytaleOfflineNodeStatusCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineNodeStatusInput>(
        service, "hytale-offline.node.status");

/// <summary>Input for the node status read.</summary>
public sealed record HytaleOfflineNodeStatusInput;

/// <summary>Stops the node through its authenticated control endpoint.</summary>
[Command("re.product/hytale-offline.node.stop",
    Summary = "Stop the out-of-process Hytale local-test node",
    Description =
        "Asks the node to stop with the control secret from the module data root. A foreign "
        + "listener or a node with a rotated secret is refused; no pid is killed.",
    Examples = new[] { "rl hytale-offline node stop" })]
public sealed class HytaleOfflineNodeStopCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineNodeStopInput>(
        service, "hytale-offline.node.stop");

/// <summary>Input for stopping the node.</summary>
public sealed record HytaleOfflineNodeStopInput;

/// <summary>The hidden daemon child that owns the node lifetime.</summary>
[Command("re.product/hytale-offline.node.run",
    Summary = "Run the Hytale local-test node",
    Visibility = CommandVisibility.Hidden,
    Execution = CommandExecution.LongRunning)]
public sealed class HytaleOfflineNodeRunCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineNodeRunInput>(
        service, "hytale-offline.node.run");

/// <summary>Input for the node process.</summary>
public sealed record HytaleOfflineNodeRunInput;

/// <summary>Shows whether the loopback CA is in the native user store.</summary>
[Command("re.product/hytale-offline.trust.status",
    Summary = "Show native trust for the Hytale local-test CA",
    Examples = new[] { "rl hytale-offline trust status" })]
public sealed class HytaleOfflineTrustStatusCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineTrustStatusInput>(
        service, "hytale-offline.trust.status");

/// <summary>Input for the native trust status read.</summary>
public sealed record HytaleOfflineTrustStatusInput;

/// <summary>Installs the loopback CA in the current user's native store.</summary>
[Command("re.product/hytale-offline.trust.install",
    Summary = "Trust the Hytale local-test CA",
    Description =
        "Installs the module's local CA in the current user's native store: the Root store on "
        + "Windows or the login keychain on macOS. Linux launches already set SSL_CERT_FILE. "
        + "Requires --yes.",
    Examples = new[] { "rl hytale-offline trust install --yes" })]
public sealed class HytaleOfflineTrustInstallCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineTrustInstallInput>(
        service, "hytale-offline.trust.install");

/// <summary>Input for installing native trust.</summary>
public sealed record HytaleOfflineTrustInstallInput(
    [property: Flag("--yes", help: "Allow changing the current user's trust store.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Removes the loopback CA from the current user's native store.</summary>
[Command("re.product/hytale-offline.trust.remove",
    Summary = "Remove native trust for the Hytale local-test CA",
    Description =
        "Removes the module's local CA from the current user's native store. Requires --yes.",
    Examples = new[] { "rl hytale-offline trust remove --yes" })]
public sealed class HytaleOfflineTrustRemoveCommand(IHytaleOfflineOperations service)
    : ProductCommand<IHytaleOfflineOperations, HytaleOfflineTrustRemoveInput>(
        service, "hytale-offline.trust.remove");

/// <summary>Input for removing native trust.</summary>
public sealed record HytaleOfflineTrustRemoveInput(
    [property: Flag("--yes", help: "Allow changing the current user's trust store.",
        Effect = ParamEffect.Write)]
    bool Yes = false);

/// <summary>Registers the local-test commands.</summary>
public static class HytaleOfflineCommandRegistration
{
    /// <summary>Adds every command in this assembly.</summary>
    public static void AddHytaleOfflineCommands(this IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddCommandsFromAssembly(
            typeof(HytaleOfflineCommandRegistration).Assembly,
            typeof(IHytaleOfflineOperations));
    }
}
