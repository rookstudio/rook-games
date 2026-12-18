using Re.Eco.SS14;

namespace Re.Module.SS14;

/// <summary>One server row in the typed list payload.</summary>
public sealed record SS14ServerRow(
    string Address,
    string Name,
    string? Description,
    int Players,
    int SoftMaxPlayers,
    IReadOnlyList<string> Tags,
    string? Region,
    string? Language,
    string? RolePlay,
    bool Whitelist,
    bool EighteenPlus,
    bool Favorite,
    bool InHistory,
    string AuthMode,
    string? ForkId,
    string? EngineVersion,
    string? GameVersion,
    string? Map,
    int? RunLevel,
    DateTimeOffset? LastConnectedAt,
    string Source);

/// <summary>One server listing plus the non-fatal hub warnings.</summary>
public sealed record SS14ServerList(
    IReadOnlyList<SS14ServerRow> Servers,
    IReadOnlyList<string> Warnings);

/// <summary>One resolved server, with its build and privacy-policy details.</summary>
public sealed record SS14ServerDetail(
    string Address,
    string Name,
    string? Description,
    int Players,
    int SoftMaxPlayers,
    IReadOnlyList<string> Tags,
    string AuthMode,
    string? AuthPublicKey,
    string? EngineVersion,
    string? ForkId,
    string? GameVersion,
    string? DownloadUrl,
    string? ManifestUrl,
    string? ManifestDownloadUrl,
    string? ManifestHash,
    bool Azc,
    string? PrivacyPolicyIdentifier,
    string? PrivacyPolicyVersion,
    string? PrivacyPolicyLink,
    string? Map,
    int? RunLevel,
    string Source,
    IReadOnlyList<SS14ServerLink> Links);

/// <summary>One configured hub.</summary>
public sealed record SS14HubRow(
    string Id,
    string Name,
    string Url,
    string? FallbackUrl,
    bool Official,
    bool Enabled);

/// <summary>The configured hubs.</summary>
public sealed record SS14HubList(IReadOnlyList<SS14HubRow> Hubs);

/// <summary>One removed hub.</summary>
public sealed record SS14HubRemoval(string Reference, bool Removed);

/// <summary>One favorite server.</summary>
public sealed record SS14FavoriteRow(string Address, string? Name, DateTimeOffset AddedAt);

/// <summary>Every favorite.</summary>
public sealed record SS14FavoriteList(IReadOnlyList<SS14FavoriteRow> Favorites);

/// <summary>One removed favorite.</summary>
public sealed record SS14FavoriteRemoval(string Address, bool Removed);

/// <summary>One connection-history row.</summary>
public sealed record SS14HistoryRow(
    string Address,
    string? Name,
    DateTimeOffset LastConnectedAt,
    int Connections);

/// <summary>Connection history.</summary>
public sealed record SS14HistoryList(IReadOnlyList<SS14HistoryRow> History);

/// <summary>The number of cleared history rows.</summary>
public sealed record SS14HistoryCleared(int Removed);

/// <summary>One SS14 account without credential material.</summary>
public sealed record SS14AccountRow(
    string Id,
    string Username,
    string? UserId,
    DateTimeOffset? ExpiresAt,
    bool Selected);

/// <summary>The SS14 account list.</summary>
public sealed record SS14AccountList(IReadOnlyList<SS14AccountRow> Accounts, string? SelectedAccountId);

/// <summary>One removed account.</summary>
public sealed record SS14AccountRemoval(string AccountId, bool Removed);

/// <summary>One installed engine.</summary>
public sealed record SS14EngineRow(
    string Version,
    string Path,
    bool Present,
    long Bytes,
    string Sha256,
    DateTimeOffset InstalledAt);

/// <summary>The installed engine list.</summary>
public sealed record SS14EngineList(IReadOnlyList<SS14EngineRow> Engines);

/// <summary>One removed engine.</summary>
public sealed record SS14EngineRemoval(string Version, bool Removed);

/// <summary>One cached content version.</summary>
public sealed record SS14ContentRow(
    long Id,
    string ForkId,
    string ForkVersion,
    string ManifestHash,
    string? EngineVersion,
    DateTimeOffset LastUsed,
    int FileCount,
    long Bytes,
    bool InUse);

/// <summary>The cached content list.</summary>
public sealed record SS14ContentList(IReadOnlyList<SS14ContentRow> Versions);

/// <summary>The content verification result.</summary>
public sealed record SS14ContentVerifyView(
    bool Healthy,
    int Versions,
    int Files,
    int MissingBlobs,
    int CorruptBlobs,
    IReadOnlyList<string> Problems);

/// <summary>The content cleanup result.</summary>
public sealed record SS14ContentCleanView(
    int VersionsRemoved,
    int BlobsRemoved,
    long BytesReclaimed,
    IReadOnlyList<long> ProtectedVersions);

/// <summary>Disk usage and counts.</summary>
public sealed record SS14StorageView(
    long DatabaseBytes,
    long EngineBytes,
    long ModuleBytes,
    long CacheBytes,
    long TotalBytes,
    int EngineCount,
    int ContentVersionCount,
    int BlobCount);

/// <summary>The local status page.</summary>
public sealed record SS14StatusView(
    IReadOnlyList<SS14EngineRow> Engines,
    IReadOnlyList<SS14ContentRow> Content,
    IReadOnlyList<SS14FavoriteRow> Favorites,
    int HistoryCount,
    string? SelectedServer,
    string? AccountId,
    string? AccountName,
    bool AccountsAvailable,
    bool Running,
    string Next);

/// <summary>One launch preview and, after approval, the supervised outcome.</summary>
public sealed record SS14PlayView(
    string Address,
    string? Name,
    string Kind,
    bool Preview,
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    string? Consent,
    string? Caveat,
    string? Next,
    IReadOnlyList<string> EngineArguments,
    SS14PlayEnvironmentView Environment)
{
    /// <summary>Non-fatal warnings from the launch gate or workflow.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The resolved build and content a launch will use.</summary>
public sealed record SS14PlayEnvironmentView(
    string EngineVersion,
    long ContentVersion,
    IReadOnlyList<string> Modules,
    bool ContentDownloaded,
    bool EngineDownloaded);

/// <summary>One bundle inspection and launch result.</summary>
public sealed record SS14BundleView(
    string Path,
    string Sha256,
    bool HasManifest,
    string? EngineVersion,
    string? BaseForkId,
    string? BaseVersion,
    bool ServerGc,
    long? ContentVersion,
    IReadOnlyList<string> Modules,
    string? OverlayZip,
    bool Preview,
    bool Started,
    bool Successful,
    int? ExitCode,
    string? Error,
    string? Next)
{
    /// <summary>Non-fatal warnings from the launch gate or workflow.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>The redial handoff result.</summary>
public sealed record SS14RedialView(Uri? Connect, string Reason, bool Spawned)
{
    /// <summary>The continuation command when redial was refused before spawning.</summary>
    public string? Next { get; init; }
}

/// <summary>The built-in engine host result.</summary>
public sealed record SS14ClientView(int ExitCode, string? Error);

/// <summary>One live engine session recorded in the content database.</summary>
public sealed record SS14SessionRow(
    int ProcessId,
    string MainModule,
    long VersionId,
    string ForkId,
    string ForkVersion,
    string? EngineVersion);

/// <summary>Every live engine session.</summary>
public sealed record SS14SessionList(IReadOnlyList<SS14SessionRow> Sessions);

/// <summary>The result of stopping SS14 sessions.</summary>
public sealed record SS14StopView(IReadOnlyList<int> Stopped, IReadOnlyList<int> Kept);

/// <summary>The newest client log, or a missing-log refusal.</summary>
public sealed record SS14LogView(string? Path, string Text, int Lines);

/// <summary>The repair result across engines and content.</summary>
public sealed record SS14RepairView(
    int EnginesRemoved,
    int VersionsRemoved,
    int BlobsRemoved,
    bool Healthy,
    IReadOnlyList<string> Problems);

/// <summary>The local diagnostic snapshot.</summary>
public sealed record SS14DoctorView(
    bool Healthy,
    IReadOnlyList<string> Findings,
    string? Next);

/// <summary>The launch settings snapshot.</summary>
public sealed record SS14SettingsView(string? ExtraArguments);

/// <summary>Maps ecosystem rows to their stable machine payloads.</summary>
internal static class SS14PayloadMap
{
    public static SS14ServerRow Server(SS14ServerView view) => new(
        view.Address,
        view.Name,
        view.Description,
        view.Players,
        view.SoftMaxPlayers,
        view.Tags,
        view.Region,
        view.Language,
        view.RolePlay,
        view.Whitelist,
        view.EighteenPlus,
        view.Favorite,
        view.InHistory,
        view.AuthMode.ToString(),
        view.ForkId,
        view.EngineVersion,
        view.GameVersion,
        view.Map,
        view.RunLevel,
        view.LastConnectedAt,
        view.Source);

    public static SS14EngineRow Engine(SS14EngineInstall install) => new(
        install.Version,
        install.Path,
        install.Present,
        install.Bytes,
        install.Sha256,
        install.InstalledAt);

    public static SS14ContentRow Content(SS14ContentVersion version) => new(
        version.Id,
        version.ForkId,
        version.ForkVersion,
        version.ManifestHash,
        version.EngineVersion,
        version.LastUsed,
        version.FileCount,
        version.Bytes,
        version.InUse);

    public static SS14SessionRow Session(SS14RunningSession session) => new(
        session.ProcessId,
        session.MainModule,
        session.VersionId,
        session.ForkId,
        session.ForkVersion,
        session.EngineVersion);

    public static SS14FavoriteRow Favorite(SS14Favorite favorite) => new(
        favorite.Address,
        favorite.Name,
        favorite.AddedAt);

    public static SS14AccountRow Account(Re.Accounts.Account account, bool selected) => new(
        account.Id,
        account.Username,
        account.ProfileId,
        account.ExpiryUtc,
        selected);
}
