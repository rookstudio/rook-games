using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.HoYo;
using Re.Product;

namespace Re.Module.HoYo;

/// <summary>Shows the local install, version facts and the exact next command without networking.</summary>
[Payload(typeof(HoYoStatusView))]
[Command("re.product/zzz.status", Summary = "Show Zenless Zone Zero install status",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl zzz status" })]
public sealed class ZzzStatusCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoStatusInput>(service, "zzz.status");

/// <summary>Persists the explicit install root and the version override used by update checks.</summary>
[Payload(typeof(HoYoSetupView))]
[Command("re.product/zzz.setup", Summary = "Point Rook at a Zenless Zone Zero install",
    Description =
        "Validate and persist an explicit game directory (the folder that contains ZenlessZoneZero.exe), "
        + "or clear it so discovery probes the documented HoYoPlay root again. --latest-version "
        + "pins the available version for update checks without a HYP request. No game file is "
        + "written.",
    Examples = new[]
    {
        "rl zzz setup --game-dir \"C:\\Program Files\\HoYoPlay\\games\\ZenlessZoneZero Game\"",
        "rl zzz setup --clear",
        "rl zzz setup --latest-version 3.4.0",
        "rl zzz setup --clear-latest-version",
    })]
public sealed class ZzzSetupCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoSetupInput>(service, "zzz.setup");

/// <summary>Describes or starts the installed client after the mandatory launch gate.</summary>
[Payload(typeof(HoYoPlayView))]
[Command("re.product/zzz.play", Summary = "Play Zenless Zone Zero",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the hand-off by default; --allow-launch asks the platform's composed launch gate "
        + "first and refuses with its next command when the client is stale. The default hand-off "
        + "starts the official HoYoPlay launcher. --direct starts ZenlessZoneZero.exe itself and bypasses "
        + "HoYoPlay's ACE and media setup.",
    Examples = new[]
    {
        "rl zzz play",
        "rl zzz play --allow-launch",
        "rl zzz play --allow-launch --direct",
    })]
public sealed class ZzzPlayCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoPlayInput>(service, "zzz.play");

/// <summary>Opens the official HoYoPlay launcher so it can own the update.</summary>
[Payload(typeof(HoYoOpenView))]
[Command("re.product/zzz.update.open", Summary = "Open the official Zenless Zone Zero launcher",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts HYP.exe or Launcher.exe under the documented HoYoPlay roots. Rook never applies "
        + "the Sophon patch itself.",
    Examples = new[] { "rl zzz update open --allow-launch" })]
public sealed class ZzzUpdateOpenCommand(IHoYoOperations service)
    : ProductCommand<IHoYoOperations, HoYoUpdateOpenInput>(service, "zzz.update.open");
