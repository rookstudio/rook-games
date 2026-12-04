using System.Text.Json.Serialization;
using Re.Abi;

namespace Re.Eco.SS14;

/// <summary>How a server treats an unauthenticated client.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SS14AuthMode
{
    /// <summary>A token is accepted but not required.</summary>
    Optional = 0,

    /// <summary>The server refuses a connection without a valid SS14 token.</summary>
    Required = 1,

    /// <summary>The server disables SS14 authentication entirely.</summary>
    Disabled = 2,
}

/// <summary>One server link the server publishes for its community.</summary>
public sealed record SS14ServerLink(string Name, string? Icon, string Url);

/// <summary>The auth block a server publishes in <c>/info</c>. The public key is the Ed25519/SS14
/// auth key the game passes as <c>ROBUST_AUTH_PUBKEY</c>; it is public, not a secret.</summary>
public sealed record SS14ServerAuth
{
    /// <summary>The server's auth policy.</summary>
    [JsonPropertyName("mode")]
    public SS14AuthMode Mode { get; init; } = SS14AuthMode.Optional;

    /// <summary>The base64 public key an SS14 auth token is bound to.</summary>
    [JsonPropertyName("public_key")]
    public string? PublicKey { get; init; }
}

/// <summary>A user-consent document a server requires before the client may connect.</summary>
public sealed record SS14PrivacyPolicy(string Link, string Identifier, string Version);

/// <summary>The build block a server publishes in <c>/info</c>. It names the engine, fork and
/// content release the client must run; any of the download fields may be self-hosted.</summary>
public sealed record SS14ServerBuild
{
    /// <summary>The RobustToolbox engine version.</summary>
    [JsonPropertyName("engine_version")]
    public string? EngineVersion { get; init; }

    /// <summary>The fork's content version identifier.</summary>
    [JsonPropertyName("version")]
    public string? Version { get; init; }

    /// <summary>The fork identifier, for diagnostics and content de-duplication.</summary>
    [JsonPropertyName("fork_id")]
    public string? ForkId { get; init; }

    /// <summary>A legacy full client archive.</summary>
    [JsonPropertyName("download_url")]
    public string? DownloadUrl { get; init; }

    /// <summary>The manifest document address.</summary>
    [JsonPropertyName("manifest_url")]
    public string? ManifestUrl { get; init; }

    /// <summary>The manifest blob download endpoint.</summary>
    [JsonPropertyName("manifest_download_url")]
    public string? ManifestDownloadUrl { get; init; }

    /// <summary>The SHA-256 of a legacy client archive.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The Blake2b-256 of the content manifest.</summary>
    [JsonPropertyName("manifest_hash")]
    public string? ManifestHash { get; init; }

    /// <summary>Whether the content is auto-zipped and self-hosted at conventional URLs.</summary>
    [JsonPropertyName("acz")]
    public bool Acz { get; init; }
}

/// <summary>The server's <c>/info</c> document, normalized into non-null collections.</summary>
public sealed record SS14ServerInfo
{
    /// <summary>The address the launcher used to reach the server.</summary>
    public string Address { get; init; } = string.Empty;

    /// <summary>The connect address the server prefers, when it differs.</summary>
    [JsonPropertyName("connect_address")]
    public string? ConnectAddress { get; init; }

    /// <summary>The human display name, when the server or hub supplied one.</summary>
    public string? Name { get; init; }

    /// <summary>The server description.</summary>
    [JsonPropertyName("desc")]
    public string? Description { get; init; }

    /// <summary>The required build.</summary>
    [JsonPropertyName("build")]
    public SS14ServerBuild? Build { get; init; }

    /// <summary>The auth policy.</summary>
    [JsonPropertyName("auth")]
    public SS14ServerAuth? Auth { get; init; }

    /// <summary>The privacy policy the server requires, when any.</summary>
    [JsonPropertyName("privacy_policy")]
    public SS14PrivacyPolicy? PrivacyPolicy { get; init; }

    /// <summary>Community links.</summary>
    [JsonPropertyName("links")]
    public IReadOnlyList<SS14ServerLink>? Links { get; init; }

    /// <summary>Live player count from the status endpoint or hub, when known.</summary>
    public int? Players { get; init; }

    /// <summary>The soft player cap from the status endpoint or hub, when known.</summary>
    public int? SoftMaxPlayers { get; init; }

    /// <summary>Server tags from the status endpoint or hub.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The current map, when published.</summary>
    public string? Map { get; init; }

    /// <summary>The current game preset, when published.</summary>
    public string? Preset { get; init; }

    /// <summary>The round start timestamp, when published.</summary>
    public string? RoundStartTime { get; init; }

    /// <summary>The run level: 0 pre-round, 1 in-round, 2 post-round.</summary>
    public int? RunLevel { get; init; }

    /// <summary>Where the metadata came from: <c>hub</c>, <c>direct</c> or <c>cache</c>.</summary>
    public string Source { get; init; } = "direct";

    /// <summary>Whether the server requires an account.</summary>
    [JsonIgnore]
    public bool RequiresAuth => Auth?.Mode == SS14AuthMode.Required;

    /// <summary>Whether the server accepts an account.</summary>
    [JsonIgnore]
    public bool AcceptsAuth => Auth?.Mode != SS14AuthMode.Disabled;
}

/// <summary>The status endpoint's live document.</summary>
public sealed record SS14ServerStatus
{
    /// <summary>The server name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>Current player count.</summary>
    [JsonPropertyName("players")]
    public int? Players { get; init; }

    /// <summary>The soft player cap.</summary>
    [JsonPropertyName("soft_max_players")]
    public int? SoftMaxPlayers { get; init; }

    /// <summary>The round start timestamp.</summary>
    [JsonPropertyName("round_start_time")]
    public string? RoundStartTime { get; init; }

    /// <summary>The run level.</summary>
    [JsonPropertyName("run_level")]
    public int? RunLevel { get; init; }

    /// <summary>Server tags.</summary>
    [JsonPropertyName("tags")]
    public IReadOnlyList<string>? Tags { get; init; }

    /// <summary>The current map.</summary>
    [JsonPropertyName("map")]
    public string? Map { get; init; }

    /// <summary>The current preset.</summary>
    [JsonPropertyName("preset")]
    public string? Preset { get; init; }
}

/// <summary>One raw entry from a hub's <c>/api/servers</c> list.</summary>
public sealed record SS14HubEntry
{
    /// <summary>The server address.</summary>
    [JsonPropertyName("address")]
    public string? Address { get; init; }

    /// <summary>The hub's last status snapshot.</summary>
    [JsonPropertyName("statusData")]
    public SS14ServerStatus? Status { get; init; }

    /// <summary>Tags the hub inferred rather than read from the server.</summary>
    [JsonPropertyName("inferredTags")]
    public IReadOnlyList<string>? InferredTags { get; init; }
}

/// <summary>One configured hub. The official hub has a fallback URL; a user hub has one.</summary>
public sealed record SS14Hub
{
    /// <summary>Stable id: <c>official</c> or a slug.</summary>
    public required string Id { get; init; }

    /// <summary>Display name.</summary>
    public required string Name { get; init; }

    /// <summary>The primary base URL, ending in a slash.</summary>
    public required string Url { get; init; }

    /// <summary>An optional second base URL tried when the primary fails.</summary>
    public string? FallbackUrl { get; init; }

    /// <summary>Whether this is the built-in official hub.</summary>
    public bool Official { get; init; }

    /// <summary>Whether the hub participates in the server list.</summary>
    public bool Enabled { get; init; } = true;
}

/// <summary>One server row a surface renders, independent of whether it came from a hub, a direct
/// address, a favorite or history.</summary>
public sealed record SS14ServerView(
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
    SS14AuthMode AuthMode,
    string? ForkId,
    string? EngineVersion,
    string? GameVersion,
    string? Map,
    int? RunLevel,
    DateTimeOffset? LastConnectedAt,
    string Source)
{
    /// <summary>The compact text a table row shows.</summary>
    public string PlayerText => SoftMaxPlayers > 0
        ? $"{Players}/{SoftMaxPlayers}"
        : Players.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The filter and sort a server listing applies. All text matching is ordinal,
/// case-insensitive; empty fields match everything.</summary>
public sealed record SS14ServerFilter
{
    /// <summary>Substring across name, description, address and tags.</summary>
    public string? Search { get; init; }

    /// <summary>A hub id, or null for every enabled hub.</summary>
    public string? HubId { get; init; }

    /// <summary>An exact tag.</summary>
    public string? Tag { get; init; }

    /// <summary>A region tag code, for example <c>eu_w</c>.</summary>
    public string? Region { get; init; }

    /// <summary>A language tag code, for example <c>en</c>.</summary>
    public string? Language { get; init; }

    /// <summary>A role-play level: <c>none</c>, <c>low</c>, <c>med</c> or <c>high</c>.</summary>
    public string? RolePlay { get; init; }

    /// <summary>Minimum current players.</summary>
    public int? MinimumPlayers { get; init; }

    /// <summary>Only favorites.</summary>
    public bool FavoritesOnly { get; init; }

    /// <summary>Only history entries.</summary>
    public bool HistoryOnly { get; init; }

    /// <summary><c>players</c> (default), <c>name</c> or <c>address</c>.</summary>
    public string Sort { get; init; } = "players";

    /// <summary>Maximum rows, or null for every match.</summary>
    public int? Limit { get; init; }
}

/// <summary>One installed engine version.</summary>
public sealed record SS14EngineInstall(
    string Version,
    string Path,
    string Sha256,
    string Signature,
    DateTimeOffset InstalledAt)
{
    /// <summary>The engine archive exists and matches its sidecar on the fast path.</summary>
    public bool Present { get; init; }

    /// <summary>The archive size in bytes.</summary>
    public long Bytes { get; init; }
}

/// <summary>One cached content version.</summary>
public sealed record SS14ContentVersion(
    long Id,
    string ForkId,
    string ForkVersion,
    string ManifestHash,
    string? EngineVersion,
    DateTimeOffset LastUsed,
    int FileCount,
    long Bytes)
{
    /// <summary>Whether a running client currently reads this version.</summary>
    public bool InUse { get; init; }
}

/// <summary>The outcome of ensuring one server's engine and content.</summary>
public sealed record SS14ResolvedEnvironment(
    string EngineVersion,
    long ContentVersion,
    IReadOnlyList<string> EngineModules,
    bool EngineDownloaded,
    bool ContentDownloaded)
{
    /// <summary>The overlay zip a replay or bundle uses, when any.</summary>
    public string? OverlayZip { get; init; }

    /// <summary>Resolved engine-module versions by module name.</summary>
    public IReadOnlyDictionary<string, string> ModuleVersions { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
}

/// <summary>The character of one launch: a live server connection or a local content bundle.</summary>
public enum SS14LaunchKind
{
    /// <summary>Join a live server.</summary>
    Server = 0,

    /// <summary>Open a local content bundle or replay.</summary>
    Bundle = 1,
}

/// <summary>One exact launch the module describes and the platform supervises.</summary>
public sealed record SS14LaunchPlan(
    SS14LaunchKind Kind,
    string SubjectId,
    string Address,
    string? Name,
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingArea,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlyDictionary<string, SecretRef> Secrets,
    string? Caveat,
    SS14ResolvedEnvironment? EnvironmentInfo)
{
    /// <summary>The engine arguments after the loader arguments, for previews and tests.</summary>
    public IReadOnlyList<string> EngineArguments { get; init; } = [];
}

/// <summary>The parsed <c>rt_content_bundle.json</c> metadata.</summary>
public sealed record SS14BundleMetadata(
    [property: JsonPropertyName("engine_version")] string? EngineVersion,
    [property: JsonPropertyName("server_gc")] bool ServerGc,
    [property: JsonPropertyName("base_build")] SS14BundleBaseBuild? BaseBuild);

/// <summary>The base build a replay overlay refers to.</summary>
public sealed record SS14BundleBaseBuild(
    [property: JsonPropertyName("fork_id")] string? ForkId,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("download_url")] string? DownloadUrl,
    [property: JsonPropertyName("hash")] string? Hash,
    [property: JsonPropertyName("manifest_url")] string? ManifestUrl,
    [property: JsonPropertyName("manifest_download_url")] string? ManifestDownloadUrl,
    [property: JsonPropertyName("manifest_hash")] string? ManifestHash)
{
    /// <summary>Projects the base build into the same shape a server publishes.</summary>
    public SS14ServerBuild ToBuild(string? engineVersion) => new()
    {
        EngineVersion = engineVersion,
        Version = Version,
        ForkId = ForkId,
        DownloadUrl = DownloadUrl,
        Hash = Hash,
        ManifestUrl = ManifestUrl,
        ManifestDownloadUrl = ManifestDownloadUrl,
        ManifestHash = ManifestHash,
    };
}
