using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.Genshin;

/// <summary>Shows the local install, version facts and the exact next command without networking.</summary>
[Command("re.product/genshin.status", Summary = "Show Genshin Impact install status",
    PayloadType = "GenshinStatusView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl genshin status" })]
public sealed class GenshinStatusCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoStatusInput>(service, "genshin.status");

/// <summary>Persists the explicit install root and the version override used by update checks.</summary>
[Command("re.product/genshin.setup", Summary = "Point Rook at a Genshin Impact install",
    PayloadType = "GenshinSetupView",
    Description =
        "Validate and persist an explicit game directory (the folder that contains GenshinImpact.exe), "
        + "or clear it so discovery probes the documented HoYoPlay root again. --latest-version "
        + "pins the available version for update checks without a HYP request. No game file is "
        + "written.",
    Examples = new[]
    {
        "rl genshin setup --game-dir \"C:\\Program Files\\HoYoPlay\\games\\Genshin Impact game\"",
        "rl genshin setup --clear",
        "rl genshin setup --latest-version 7.2.0",
        "rl genshin setup --clear-latest-version",
    })]
public sealed class GenshinSetupCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoSetupInput>(service, "genshin.setup");

/// <summary>Describes or starts the installed client after the mandatory launch gate.</summary>
[Command("re.product/genshin.play", Summary = "Play Genshin Impact",
    PayloadType = "GenshinPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the hand-off by default; --allow-launch asks the platform's composed launch gate "
        + "first and refuses with its next command when the client is stale. The default hand-off "
        + "starts the official HoYoPlay launcher. --direct starts GenshinImpact.exe itself and bypasses "
        + "HoYoPlay's ACE and media setup.",
    Examples = new[]
    {
        "rl genshin play",
        "rl genshin play --allow-launch",
        "rl genshin play --allow-launch --direct",
    })]
public sealed class GenshinPlayCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoPlayInput>(service, "genshin.play");

/// <summary>Opens the official HoYoPlay launcher so it can own the update.</summary>
[Command("re.product/genshin.update.open", Summary = "Open the official Genshin Impact launcher",
    PayloadType = "GenshinOpenView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts HYP.exe or Launcher.exe under the documented HoYoPlay roots. Rook never applies "
        + "the Sophon patch itself.",
    Examples = new[] { "rl genshin update open" })]
public sealed class GenshinUpdateOpenCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoUpdateOpenInput>(service, "genshin.update.open");
