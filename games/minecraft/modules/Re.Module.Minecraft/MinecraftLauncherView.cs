using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Projects a durable Minecraft instance into the shared GUI payload. Kept in one place so
/// the instance commands and the home-screen snapshot cannot describe the same instance
/// differently. The platform view is game-neutral: Minecraft's loader, Java policy, memory, window,
/// server, JVM arguments, environment and hooks travel as stable facts rather than as fields every
/// game must pretend to have.</summary>
internal static class MinecraftLauncherView
{
    /// <summary>Stable fact keys a surface may render without parsing a label.</summary>
    internal const string LoaderFact = "loader";
    internal const string LoaderUidFact = "loaderUid";
    internal const string LoaderVersionFact = "loaderVersion";
    internal const string LoaderNameFact = "loaderName";
    internal const string LoaderSummaryFact = "loaderSummary";
    internal const string SideFact = "side";
    internal const string JavaFact = "java";
    internal const string MemoryFact = "memory";
    internal const string WindowFact = "window";
    internal const string ServerFact = "server";
    internal const string QuickPlayWorldFact = "quickPlayWorld";
    internal const string JvmArgsFact = "jvmArgs";
    internal const string EnvironmentFact = "environment";
    internal const string HooksFact = "hooks";
    internal const string GroupFact = "group";
    internal const string NotesFact = "notes";
    internal const string ComponentsFact = "components";

    /// <summary>A pinned loader as a display name and stable uid, or null for vanilla.</summary>
    public static LauncherLoaderView? Loader(MinecraftLoader? loader) =>
        loader is null
            ? null
            : new LauncherLoaderView(loader.Uid, LoaderName(loader.Uid), loader.Version);

    /// <summary>The neutral instance view, including its immutable game/loader and the launch
    /// preferences published as facts. An optional image lets a caller that already owns the icon
    /// hand it to the surface instead of making the platform guess.</summary>
    public static LauncherInstanceView Instance(
        MinecraftInstance instance,
        bool selected,
        ImageRef? image = null)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LoaderFact] = LoaderToken(instance.Loader),
            [LoaderSummaryFact] = LoaderSummary(instance.Loader),
            [SideFact] = "client",
            [JavaFact] = JavaSummary(instance.Java),
            [MemoryFact] =
                $"{instance.Launch.MinimumMemoryMiB}-{instance.Launch.MaximumMemoryMiB} MiB",
            [WindowFact] = WindowSummary(instance.Launch),
            [ServerFact] = ServerSummary(instance.Launch),
            [QuickPlayWorldFact] = QuickPlaySummary(instance.Launch),
            [JvmArgsFact] = JvmArgsSummary(instance.Launch),
            [EnvironmentFact] = EnvironmentSummary(instance.Launch),
            [HooksFact] = HooksSummary(instance.Launch),
            [GroupFact] = instance.Group ?? "ungrouped",
            [NotesFact] = instance.Notes ?? "none",
            [ComponentsFact] = ComponentsSummary(instance),
        };
        if (instance.Loader is { } loader)
        {
            facts[LoaderUidFact] = loader.Uid;
            facts[LoaderVersionFact] = loader.Version;
        }
        return new LauncherInstanceView(
            instance.Id,
            instance.DisplayName,
            MinecraftReadiness.EcosystemId,
            instance.GameVersion,
            selected,
            instance.Install.ActiveSeal is not null,
            instance.Install.PendingSeal is not null,
            instance.SelectedAccountId)
        {
            Facts = facts,
            Image = image,
        };
    }

    /// <summary>The human loader name for a pinned loader uid. Falls back to the raw uid for a
    /// loader this surface does not name, so an unexpected pin is shown honestly rather than
    /// mislabelled.</summary>
    public static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };

    /// <summary>The human loader name a target shows, including Vanilla when no loader is pinned.
    /// Unlike <see cref="LoaderToken"/>, this value is display text and never a machine token.</summary>
    public static string LoaderDisplayName(MinecraftLoader? loader) =>
        loader is null ? "Vanilla" : LoaderName(loader.Uid);

    /// <summary>The lowercase loader token a diagnostics rule filter matches, or vanilla.</summary>
    public static string LoaderToken(MinecraftLoader? loader) =>
        loader is null ? "vanilla" : LoaderName(loader.Uid).ToLowerInvariant();

    /// <summary>The loader as one display fact: vanilla or the named family and its version.</summary>
    public static string LoaderSummary(MinecraftLoader? loader) =>
        loader is null ? "vanilla" : $"{LoaderName(loader.Uid)} {loader.Version}";

    /// <summary>The imported pack as one display fact, or "none". The recorded name is preferred so
    /// a rename of the source project does not rewrite what the instance says it came from.</summary>
    public static string PackSummary(MinecraftInstance instance) =>
        instance.Pack is { } pack
            ? $"{pack.Name ?? pack.ProjectId} {pack.Version} ({pack.Format})"
            : "none";

    public static string JavaSummary(MinecraftJavaPolicy java) => java.Mode switch
    {
        MinecraftJavaMode.Explicit => $"explicit ({java.Target})",
        MinecraftJavaMode.Managed => java.RequiredMajor is { } major
            ? $"managed (Java {major})"
            : "managed",
        MinecraftJavaMode.Discovered => "discovered",
        _ => "automatic",
    };

    public static string WindowSummary(MinecraftLaunchSettings launch) =>
        launch.Fullscreen
            ? $"{launch.Width}x{launch.Height} (fullscreen)"
            : $"{launch.Width}x{launch.Height}";

    public static string ServerSummary(MinecraftLaunchSettings launch) =>
        launch.ServerAddress is null
            ? "none"
            : launch.ServerPort is { } port
                ? $"{launch.ServerAddress}:{port}"
                : launch.ServerAddress;

    public static string QuickPlaySummary(MinecraftLaunchSettings launch) =>
        launch.QuickPlayWorld ?? "none";

    public static string JvmArgsSummary(MinecraftLaunchSettings launch) =>
        launch.ExtraJvmArguments.Count == 0
            ? "none"
            : string.Join(' ', launch.ExtraJvmArguments);

    public static string EnvironmentSummary(MinecraftLaunchSettings launch) =>
        launch.EnvironmentVariables.Count == 0
            ? "none"
            : string.Join(", ", launch.EnvironmentVariables.Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>The user-pinned component count as one display fact, naming disabled pins so a
    /// component that is intentionally off is not mistaken for one that failed to load.</summary>
    public static string ComponentsSummary(MinecraftInstance instance)
    {
        var pinned = instance.Components.Count;
        if (pinned == 0)
            return "none";
        var disabled = instance.Components.Count(component => !component.Enabled);
        return disabled == 0
            ? $"{pinned} pinned"
            : $"{pinned} pinned ({disabled} disabled)";
    }

    /// <summary>The configured pre-launch and post-exit commands as one display fact.</summary>
    public static string HooksSummary(MinecraftLaunchSettings launch) =>
        launch.PreLaunchCommand is null && launch.PostExitCommand is null
            ? "none"
            : $"pre: {launch.PreLaunchCommand ?? "none"}; post: {launch.PostExitCommand ?? "none"}";
}
