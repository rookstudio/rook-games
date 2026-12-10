namespace Re.Module.Honkai;

/// <summary>The local install facts a surface shows without a network read.</summary>
public sealed record HonkaiStatusView(
    string? Installation,
    string? Source,
    bool SteamInstall,
    string? Version,
    string? Channel,
    string? SubChannel,
    string? Cps,
    string? SdkVersion,
    string? Branch,
    string? ExplicitRoot,
    string? LatestVersionOverride,
    string? UserData,
    string? Next,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings);

/// <summary>The result of persisting a root or a latest-version override.</summary>
public sealed record HonkaiSetupView(
    string? GameDirectory,
    string? LatestVersionOverride,
    bool Found,
    bool Ready,
    string? Version,
    string? Next,
    IReadOnlyList<string> Warnings);

/// <summary>The exact command Play would start, or the launch that was started.</summary>
public sealed record HonkaiPlayView(
    string Action,
    string Command,
    bool Started,
    string? Version,
    string? Next,
    string? Detail);

/// <summary>The official launcher or Steam hand-off the update-open command started.</summary>
public sealed record HonkaiOpenView(
    string Action,
    string Command,
    bool Started,
    string? Detail);
