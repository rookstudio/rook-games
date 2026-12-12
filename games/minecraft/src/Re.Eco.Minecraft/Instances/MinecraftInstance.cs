using Re.Abi;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Instances;

/// <summary>A durable, launcher-owned Minecraft instance descriptor.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftInstance
{
    public const string ComponentId = MinecraftPlugin.Kind;
    public const int SchemaVersion = 1;
    public const int CurrentLayoutVersion = 1;

    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    /// <summary>An optional flat group label for the instance list. It is display metadata, not a
    /// storage namespace: renaming or clearing a group never moves a file.</summary>
    public string? Group { get; init; }
    /// <summary>Free-form notes shown beside the instance. They are local metadata only and never
    /// reach a launch, an install plan or a shared profile.</summary>
    public string? Notes { get; init; }
    public required string GameVersion { get; init; }
    public MinecraftLoader? Loader { get; init; }
    public required string StorageRoot { get; init; }
    public int LayoutVersion { get; init; } = CurrentLayoutVersion;
    public string? SelectedAccountId { get; init; }
    public MinecraftJavaPolicy Java { get; init; } = new();
    public MinecraftLaunchSettings Launch { get; init; } = new();
    public long DesiredModRevision { get; init; }
    public MinecraftPackProvenance? Pack { get; init; }
    /// <summary>User-pinned components, including local jar components. The game and loader are
    /// base roots and are not repeated here; ordering and dependency overrides are applied by
    /// <see cref="MinecraftComponents"/>.</summary>
    public IReadOnlyList<MinecraftComponent> Components { get; init; } = [];
    public MinecraftInstallState Install { get; init; } = new();
    public bool AdoptedLegacyLayout { get; init; }
}

/// <summary>An exact loader component pinned by an instance.</summary>
internal sealed record MinecraftLoader(string Uid, string Version)
{
    public static MinecraftLoader Fabric(string version) => new(WellKnownUids.Fabric, version);

    public static MinecraftLoader Quilt(string version) => new(WellKnownUids.Quilt, version);

    public static MinecraftLoader Forge(string version) => new(WellKnownUids.Forge, version);

    public static MinecraftLoader NeoForge(string version) => new(WellKnownUids.NeoForge, version);

    public static MinecraftLoader LiteLoader(string version) => new(WellKnownUids.LiteLoader, version);
}

internal enum MinecraftJavaMode
{
    Automatic,
    Managed,
    Discovered,
    Explicit,
}

/// <summary>How the instance chooses a compatible Java runtime.</summary>
internal sealed record MinecraftJavaPolicy(
    MinecraftJavaMode Mode = MinecraftJavaMode.Automatic,
    string? Target = null,
    int? RequiredMajor = null);

/// <summary>Launch preferences which contain no credentials or machine paths. Memory is held in
/// MiB and the window in pixels; the launch path turns them into the JVM heap bounds and the
/// game's window and auto-join flags. A null <see cref="ServerAddress"/> means the game opens to its
/// own menu, and <see cref="ServerPort"/> is read only alongside an address.
/// <see cref="ExtraJvmArguments"/> are appended after the heap bounds (so a user value overrides a
/// heap default) and <see cref="EnvironmentVariables"/> are handed to the supervised game process;
/// both default to empty.</summary>
internal sealed record MinecraftLaunchSettings(
    int MinimumMemoryMiB = 512,
    int MaximumMemoryMiB = 4096,
    int Width = 854,
    int Height = 480,
    string? ServerAddress = null,
    ushort? ServerPort = null,
    bool Fullscreen = false)
{
    private static readonly IReadOnlyDictionary<string, string> NoEnvironment =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Extra JVM argument tokens contributed by the user, each a whole argument (e.g.
    /// <c>-XX:+UseZGC</c>). Appended after the heap bounds so a user value wins over a heap default.</summary>
    public IReadOnlyList<string> ExtraJvmArguments { get; init; } = [];

    /// <summary>Extra environment variables for the game process, keyed by variable name. Merged
    /// onto the launcher's own environment at the supervised process boundary.</summary>
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } = NoEnvironment;

    /// <summary>The world folder to open with Minecraft's Quick Play singleplayer flag. It is a
    /// per-instance preference, not a path: the game resolves it under its own saves directory.
    /// Null opens the title screen. Mutually exclusive with <see cref="ServerAddress"/>.</summary>
    public string? QuickPlayWorld { get; init; }

    /// <summary>A shell command run before the game starts; a non-zero exit aborts the launch before
    /// the game process is created. Null means none. Runs as a declared, journalled kernel step, not
    /// a passthrough to a blind shell — see the launch workflow.</summary>
    public string? PreLaunchCommand { get; init; }

    /// <summary>A shell command run after the game process exits, only when it actually started; its
    /// failure makes the launch unsuccessful but does not unstart the game. Null means none.</summary>
    public string? PostExitCommand { get; init; }
}

/// <summary>Origin of a pack which contributed the current desired state: the format and provider
/// project it came from, the exact version id that was applied, a digest of the bytes it was read
/// from, and the published name when one is known so a surface shows a recognizable identity
/// rather than only a slug.</summary>
internal sealed record MinecraftPackProvenance(
    string Format,
    string ProjectId,
    string Version,
    string Digest,
    string? Name = null);

/// <summary>Immutable install generation currently active and the generation being prepared.</summary>
internal sealed record MinecraftInstallState(
    string? ActiveSeal = null,
    string? PendingSeal = null,
    long AppliedModRevision = 0);
