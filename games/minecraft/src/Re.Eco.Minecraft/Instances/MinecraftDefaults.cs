using Re.Abi;

namespace Re.Eco.Minecraft.Instances;

/// <summary>The launcher's durable per-game defaults for new instances: the launch preferences a
/// person sets once and wants every new instance to start from. It is deliberately not a launch
/// profile — a server to auto-join, hooks, environment variables, an account and a storage path are
/// all per-instance facts and have no home here. An explicit value on <c>instance create</c> always
/// wins over the corresponding default.</summary>
[Component(ComponentId, SchemaVersion)]
internal sealed record MinecraftDefaults
{
    public const string ComponentId = "eco.minecraft/defaults";
    public const int SchemaVersion = 1;

    /// <summary>The single durable key. Defaults are one record, not a per-instance one, so they are
    /// stored under a fixed id and read back by the same.</summary>
    public const string CurrentId = "current";

    /// <summary>The built-in launch values an instance gets when no defaults component exists. They
    /// match <see cref="MinecraftLaunchSettings"/>'s own defaults so a fresh install behaves exactly
    /// as it did before defaults became durable.</summary>
    public const int BuiltInMinimumMemoryMiB = 512;
    public const int BuiltInMaximumMemoryMiB = 4096;
    public const int BuiltInWidth = 854;
    public const int BuiltInHeight = 480;

    public int MinimumMemoryMiB { get; init; } = BuiltInMinimumMemoryMiB;
    public int MaximumMemoryMiB { get; init; } = BuiltInMaximumMemoryMiB;
    public int Width { get; init; } = BuiltInWidth;
    public int Height { get; init; } = BuiltInHeight;
    public bool Fullscreen { get; init; }
    public IReadOnlyList<string> ExtraJvmArguments { get; init; } = [];
    public MinecraftJavaPolicy Java { get; init; } = new();

    /// <summary>The values used when no defaults component is stored.</summary>
    public static MinecraftDefaults BuiltIn => new();

    /// <summary>The launch settings a new instance inherits from these defaults. Only the fields
    /// that are genuinely global are projected; the per-instance launch facts stay at their own
    /// defaults.</summary>
    public MinecraftLaunchSettings ToLaunchSettings() => new(
        MinimumMemoryMiB,
        MaximumMemoryMiB,
        Width,
        Height,
        Fullscreen: Fullscreen)
    {
        ExtraJvmArguments = ExtraJvmArguments,
    };

    /// <summary>Validates the whole settled record through the same rules an instance's launch
    /// settings and Java policy go through, so a stored default can never be a value the instance
    /// registry would later refuse.</summary>
    public void Validate(string parameter)
    {
        MinecraftInstanceRules.Launch(ToLaunchSettings(), parameter);
        MinecraftInstanceRules.Java(Java, parameter);
        // The CLI accepts only an absolute path for an explicit policy; a durable default must meet
        // the same bar so a hand-edited row cannot introduce a relative executable later.
        if (Java.Mode == MinecraftJavaMode.Explicit
            && !Path.IsPathFullyQualified(Java.Target!))
            throw new ArgumentException(
                "An explicit Java default must be an absolute path.", parameter);
    }
}

/// <summary>Reads and writes the one durable <see cref="MinecraftDefaults"/> record over the active
/// store. A missing component reads as <see cref="MinecraftDefaults.BuiltIn"/>, so callers never
/// have to special-case a fresh install.</summary>
internal sealed class MinecraftDefaultsRegistry
{
    private static readonly EntityRef DefaultsEntity =
        new(MinecraftDefaults.ComponentId, MinecraftDefaults.CurrentId);
    private readonly IStore _store;

    public MinecraftDefaultsRegistry(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public async Task<MinecraftDefaults> LoadAsync(CancellationToken ct = default) =>
        await _store.GetAsync<MinecraftDefaults>(DefaultsEntity, ct).ConfigureAwait(false)
        ?? MinecraftDefaults.BuiltIn;

    /// <summary>Validates and persists the whole record in one durable write. Validation runs
    /// before the write, so an invalid default set leaves the previous one intact.</summary>
    public async Task<MinecraftDefaults> SaveAsync(
        MinecraftDefaults defaults,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        defaults.Validate(nameof(defaults));
        await _store.SetAsync(DefaultsEntity, defaults, ct).ConfigureAwait(false);
        return defaults;
    }
}
