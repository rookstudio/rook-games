using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Honkai;

/// <summary>Honkai use cases exposed to the separate <c>rl honkai</c> surface.</summary>
public interface IHonkaiOperations : IProductOperations;

/// <summary>Shows the local install, version facts and the exact next command without networking.</summary>
[Command("re.product/honkai.status", Summary = "Show Honkai Impact 3rd install status",
    PayloadType = "HonkaiStatusView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl honkai status" })]
public sealed class HonkaiStatusCommand(IHonkaiOperations service)
    : ProductCommand<IHonkaiOperations, HonkaiStatusInput>(service, "honkai.status");

/// <summary>Input for the local status read.</summary>
public sealed record HonkaiStatusInput();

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
public sealed class HonkaiSetupCommand(IHonkaiOperations service)
    : ProductCommand<IHonkaiOperations, HonkaiSetupInput>(service, "honkai.setup");

/// <summary>Input for persisting the explicit root or the latest-version override.</summary>
public sealed record HonkaiSetupInput(
    [property: Option("--game-dir", help:
        "The install root that contains BH3.exe; it is validated before it is persisted.")]
    string? GameDirectory = null,
    [property: Flag("--clear", help: "Forget the persisted root and resume default discovery.",
        Effect = ParamEffect.Delete)]
    bool Clear = false,
    [property: Option("--latest-version", help:
        "Pin the available client version used by update checks, bypassing the HYP request.")]
    string? LatestVersion = null,
    [property: Flag("--clear-latest-version", help: "Forget the pinned available version.",
        Effect = ParamEffect.Delete)]
    bool ClearLatestVersion = false);

/// <summary>Describes or starts the installed client after the mandatory update gate.</summary>
[Command("re.product/honkai.play", Summary = "Play Honkai Impact 3rd",
    PayloadType = "HonkaiPlayView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Describe the process by default; --allow-launch asks the platform's mandatory update gate "
        + "first and refuses with the gate's next command when the client is stale. A native "
        + "install starts BH3.exe on Windows; a Steam install hands off to Steam.",
    Examples = new[]
    {
        "rl honkai play",
        "rl honkai play --allow-launch",
    })]
public sealed class HonkaiPlayCommand(IHonkaiOperations service)
    : ProductCommand<IHonkaiOperations, HonkaiPlayInput>(service, "honkai.play");

/// <summary>Input for Play.</summary>
public sealed record HonkaiPlayInput(
    [property: Flag("--allow-launch", help:
        "Actually run the mandatory update gate and start the client or the Steam hand-off.",
        Effect = ParamEffect.Process)]
    bool AllowLaunch = false);

/// <summary>Opens the official HoYoPlay launcher (or Steam) so it can own the update.</summary>
[Command("re.product/honkai.update.open", Summary = "Open the official Honkai Impact 3rd launcher",
    PayloadType = "HonkaiOpenView",
    Execution = CommandExecution.ExternalHandoff,
    Description =
        "Starts HYP.exe or Launcher.exe under the documented HoYoPlay roots, or the Steam client "
        + "for a Steam install. Rook never applies the Sophon patch itself.",
    Examples = new[] { "rl honkai update open" })]
public sealed class HonkaiUpdateOpenCommand(IHonkaiOperations service)
    : ProductCommand<IHonkaiOperations, HonkaiUpdateOpenInput>(service, "honkai.update.open");

/// <summary>Input for the external update hand-off.</summary>
public sealed record HonkaiUpdateOpenInput();
