using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.HoYo;

/// <summary>Shows the local install, version facts and the exact next command without networking.</summary>
[Payload(typeof(HoYoStatusView))]
[Command("re.product/hsr.status", Summary = "Show Honkai: Star Rail install status",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl hsr status" })]
public sealed class HsrStatusCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoStatusInput>(service, "hsr.status");

/// <summary>Persists the explicit install root and the version override used by update checks.</summary>
[Payload(typeof(HoYoSetupView))]
[Command("re.product/hsr.setup", Summary = "Point Rook at a Honkai: Star Rail install",
    Description =
        "Validate and persist an explicit game directory (the folder that contains StarRail.exe), "
        + "or clear it so discovery probes the documented HoYoPlay root again. --latest-version "
        + "pins the available version for update checks without a HYP request. No game file is "
        + "written.",
    Examples = new[]
    {
        "rl hsr setup --game-dir \"C:\\Program Files\\HoYoPlay\\games\\Star Rail Games\"",
        "rl hsr setup --clear",
        "rl hsr setup --latest-version 4.7.0",
        "rl hsr setup --clear-latest-version",
    })]
public sealed class HsrSetupCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoSetupInput>(service, "hsr.setup");

/// <summary>Describes or starts the installed client after the mandatory launch gate.</summary>
[Payload(typeof(HoYoPlayView))]
[Command("re.product/hsr.play", Summary = "Play Honkai: Star Rail",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the hand-off by default; --allow-launch asks the platform's composed launch gate "
        + "first and refuses with its next command when the client is stale. The default hand-off "
        + "starts the official HoYoPlay launcher. --direct starts StarRail.exe itself and bypasses "
        + "HoYoPlay's ACE and media setup.",
    Examples = new[]
    {
        "rl hsr play",
        "rl hsr play --allow-launch",
        "rl hsr play --allow-launch --direct",
    })]
public sealed class HsrPlayCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoPlayInput>(service, "hsr.play");

/// <summary>Opens the official HoYoPlay launcher so it can own the update.</summary>
[Payload(typeof(HoYoOpenView))]
[Command("re.product/hsr.update.open", Summary = "Open the official Honkai: Star Rail launcher",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts HYP.exe or Launcher.exe under the documented HoYoPlay roots. Rook never applies "
        + "the Sophon patch itself.",
    Examples = new[] { "rl hsr update open --allow-launch" })]
public sealed class HsrUpdateOpenCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoUpdateOpenInput>(service, "hsr.update.open");
