using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.Honkai;

/// <summary>Shows the local install, version facts and the exact next command without networking.</summary>
[Command("re.product/honkai.status", Summary = "Show Honkai Impact 3rd install status",
    PayloadType = "HonkaiStatusView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl honkai status" })]
public sealed class HonkaiStatusCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoStatusInput>(service, "honkai.status");

/// <summary>Persists the explicit install root and the version override used by update checks.</summary>
[Command("re.product/honkai.setup", Summary = "Point Rook at a Honkai Impact 3rd install",
    PayloadType = "HonkaiSetupView",
    Description =
        "Validate and persist an explicit game directory (the folder that contains BH3.exe), or "
        + "clear it so discovery probes the documented defaults again. --latest-version pins the "
        + "available version for update checks without a HYP request. No game file is written.",
    Examples = new[]
    {
        "rl honkai setup --game-dir \"C:\\Program Files\\Honkai Impact 3rd glb\\Games\"",
        "rl honkai setup --clear",
        "rl honkai setup --latest-version 9.1.0",
        "rl honkai setup --clear-latest-version",
    })]
public sealed class HonkaiSetupCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoSetupInput>(service, "honkai.setup");

/// <summary>Describes or starts the installed client after the mandatory launch gate.</summary>
[Command("re.product/honkai.play", Summary = "Play Honkai Impact 3rd",
    PayloadType = "HonkaiPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the hand-off by default; --allow-launch asks the platform's composed launch gate "
        + "first and refuses with its next command when the client is stale. The default hand-off "
        + "starts the official HoYoPlay launcher, or Steam for a Steam install. --direct starts "
        + "BH3.exe itself and bypasses HoYoPlay's ACE and media setup.",
    Examples = new[]
    {
        "rl honkai play",
        "rl honkai play --allow-launch",
        "rl honkai play --allow-launch --direct",
    })]
public sealed class HonkaiPlayCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoPlayInput>(service, "honkai.play");

/// <summary>Opens the official HoYoPlay launcher (or Steam) so it can own the update.</summary>
[Command("re.product/honkai.update.open", Summary = "Open the official Honkai Impact 3rd launcher",
    PayloadType = "HonkaiOpenView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts HYP.exe or Launcher.exe under the documented HoYoPlay roots, or the Steam client "
        + "for a Steam install. Rook never applies the Sophon patch itself.",
    Examples = new[] { "rl honkai update open" })]
public sealed class HonkaiUpdateOpenCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoUpdateOpenInput>(service, "honkai.update.open");
