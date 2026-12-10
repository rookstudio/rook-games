using Re.Product;

namespace Re.Eco.Terraria;

/// <summary>Chooses the one command a person should run next from local Steam and bootstrap
/// facts. The prose and the typed command come from the same branches, so a surface cannot
/// disagree with the status text.</summary>
public static class TerrariaNext
{
    /// <summary>The exact install request for a new Steam installation.</summary>
    public const string Install =
        "rl terraria install --edition tmodloader --allow-launch";

    /// <summary>The exact Play request once tModLoader is installed and bootstrapped.</summary>
    public const string Play = "rl terraria play --allow-launch";

    /// <summary>The exact next command, when the status names one a surface can dispatch without
    /// parsing prose. A missing Steam client has no launcher command that fixes it, so the typed
    /// answer is null and the prose keeps the external instruction.</summary>
    public static LauncherNextCommand? TypedCommand(TerrariaStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.SteamFound)
            return null;
        if (!status.TModLoader.Installed)
            return new LauncherNextCommand(
                "terraria install",
                ["--edition", "tmodloader", "--allow-launch"]);
        if (status.Bootstrap.Pending)
            return new LauncherNextCommand(
                "terraria play",
                ["--edition", "tmodloader", "--allow-launch"]);
        return new LauncherNextCommand("terraria play", ["--allow-launch"]);
    }

    /// <summary>Plans the next step from the current status.</summary>
    public static string Command(TerrariaStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.SteamFound)
            return "Install Steam, then run: rl terraria status";
        if (!status.TModLoader.Installed)
            return Install;
        if (status.Bootstrap.Pending)
            return "rl terraria play --edition tmodloader --allow-launch"
                + "  # first launch bootstraps";
        return Play;
    }
}
