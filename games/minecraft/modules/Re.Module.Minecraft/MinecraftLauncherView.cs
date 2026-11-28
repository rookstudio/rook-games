using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Projects a durable Minecraft instance into the shared GUI payload. Kept in one place so
/// the instance commands and the home-screen snapshot cannot describe the same instance
/// differently.</summary>
internal static class MinecraftLauncherView
{
    /// <summary>A pinned loader as a display name and stable uid, or null for vanilla.</summary>
    public static LauncherLoaderView? Loader(MinecraftLoader? loader) =>
        loader is null
            ? null
            : new LauncherLoaderView(loader.Uid, LoaderName(loader.Uid), loader.Version);

    /// <summary>The typed instance view, including its immutable game/loader and editable launch
    /// preferences.</summary>
    public static LauncherInstanceView Instance(MinecraftInstance instance, bool selected) =>
        new(
            instance.Id,
            instance.DisplayName,
            MinecraftReadiness.EcosystemId,
            instance.GameVersion,
            Loader(instance.Loader),
            selected,
            instance.Install.ActiveSeal is not null,
            instance.Install.PendingSeal is not null,
            instance.SelectedAccountId,
            new LauncherJavaView(
                instance.Java.Mode.ToString(),
                instance.Java.Target,
                instance.Java.RequiredMajor),
            new LauncherLaunchView(
                instance.Launch.MinimumMemoryMiB,
                instance.Launch.MaximumMemoryMiB,
                new LauncherWindowView(
                    instance.Launch.Width,
                    instance.Launch.Height,
                    instance.Launch.Fullscreen),
                new LauncherServerView(
                    instance.Launch.ServerAddress,
                    instance.Launch.ServerPort),
                instance.Launch.ExtraJvmArguments,
                instance.Launch.EnvironmentVariables,
                instance.Launch.PreLaunchCommand,
                instance.Launch.PostExitCommand));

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
}
