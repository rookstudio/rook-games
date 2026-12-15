using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace Re.Module.Minecraft;

/// <summary>One guided command from an installed instance to a running game: it resolves a
/// Microsoft account that owns Minecraft: Java Edition, resolves or creates the selected instance,
/// installs it when needed and launches it when consented to. Without that proof the only
/// account-free path is the official demo behind <c>--demo</c>; a guided run never creates an
/// offline account.</summary>
[Payload(typeof(LauncherPlayView))]
[Command("re.product/minecraft.play", Summary = "Set up and launch Minecraft in one step",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "A guided first run. It uses the selected account, which must be a Microsoft account that "
        + "owns Minecraft: Java Edition, or the account --account names; an offline account is not "
        + "proof of ownership. Without that proof it refuses and names "
        + "'rl account login-capability minecraft:java-session' and the account-free official demo "
        + "('rl minecraft play --demo'). It uses the selected instance, or creates one named Main "
        + "(or the given NAME). On a terminal, creating an instance asks for the Minecraft version "
        + "and mod loader (and the loader version when one is chosen); flags answer the same "
        + "questions without a prompt, and --yes takes the catalog's recommended release and "
        + "vanilla. It then installs what is missing and launches the game when --allow-launch or "
        + "--yes consents. Download consent is never assumed: without --allow-sources or --yes the "
        + "declared hosts and planned bytes are shown and confirmed interactively, and a "
        + "non-interactive run fails with the exact command to re-run.",
    Examples = new[]
    {
        "rl minecraft play",
        "rl minecraft play --yes",
        "rl minecraft play --demo",
        "rl minecraft play Survival --game-version 1.20.1 --yes",
        "rl minecraft play Fabric120 --game-version 1.20.1 --loader fabric --loader-version VERSION --yes",
    })]
public sealed class PlayCommand(IInstanceOperations service)
    : ProductCommand<IInstanceOperations, PlayInput>(service, "instance.play");

/// <summary>Input for the guided play command. An omitted NAME keeps the selected instance or
/// creates Main; on a terminal an omitted game version and loader are chosen interactively.</summary>
public sealed record PlayInput(
    [property: Argument("name", required: false, help:
        "Instance name to use or create. Defaults to the selected instance, or Main.")]
    string? Name = null,
    [property: Option("--game-version", help:
        "Minecraft version for an instance that has to be created. On a terminal the version is "
        + "chosen interactively; without a prompt it defaults to the catalog's recommended release "
        + "when metadata is reachable.")]
    string? GameVersion = null,
    [property: Option("--loader", help:
        "Mod loader for a created instance: fabric, quilt, forge, neoforge or liteloader. Omit to "
        + "choose interactively on a terminal, or for vanilla without a prompt.")]
    LoaderKind? Loader = null,
    [property: Option("--loader-version", help:
        "Loader version for a created instance; required whenever --loader is given.")]
    string? LoaderVersion = null,
    [property: Option("--offline-name", help:
        "Local player name for the account-free official demo; only used with --demo. Defaults to "
        + "Player.")]
    string? OfflineName = null,
    [property: Option("--account", help:
        "Existing account to play as (id or username). It must be a Microsoft account that owns "
        + "Minecraft: Java Edition when a download or an offline launch is involved."),
        Completer(typeof(AccountCompleter))]
    string? Account = null,
    [property: Option("--allow-sources", help:
        "Allow downloads from these comma-separated host prefixes, or 'all'. Without it the "
        + "declared hosts and planned bytes are confirmed, or the run fails with the exact command.",
        Effect = ParamEffect.Network)]
    string? AllowSources = null,
    [property: Flag("--allow-launch", help:
        "Consent to starting the game process. Without it an interactive run asks, and a "
        + "non-interactive run fails with the exact command.", Effect = ParamEffect.Process)]
    bool AllowLaunch = false,
    [property: Flag("--offline", help:
        "Launch under the offline identity even when an online account is selected. The selected "
        + "account must still prove a Microsoft Minecraft: Java Edition licence; an offline "
        + "account alone is refused.")]
    bool Offline = false,
    [property: Flag("--demo", help:
        "Download and start the official Minecraft demo without any account. The demo is the "
        + "ordinary client in demo mode; it needs no Microsoft sign-in and cannot play online.")]
    bool Demo = false,
    [property: Flag("--yes", help:
        "Consent to every declared download source and to starting the game. Never prompts.",
        Effect = ParamEffect.Network | ParamEffect.Process)]
    bool Yes = false);
