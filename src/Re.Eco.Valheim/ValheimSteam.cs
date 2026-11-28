namespace Re.Eco.Valheim;

/// <summary>Stable Steam and loader identities. They are data, not a launch path: native starts go
/// through the BepInEx script and Steam starts go through the Steam client.</summary>
public static class ValheimSteam
{
    /// <summary>The Valheim Steam app id.</summary>
    public const uint AppId = 892970;

    /// <summary>The product name this ecosystem exposes.</summary>
    public const string DisplayName = "Valheim";

    /// <summary>The native Linux executable inside the install directory.</summary>
    public const string LinuxExecutable = "valheim.x86_64";

    /// <summary>The Windows executable inside the install directory.</summary>
    public const string WindowsExecutable = "valheim.exe";

    /// <summary>The macOS bundle inside the install directory.</summary>
    public const string MacBundle = "Valheim.app";

    /// <summary>The BepInEx client start script shipped by the pack.</summary>
    public const string StartScript = "start_game_bepinex.sh";

    /// <summary>The BepInEx dedicated-server start script shipped by the pack.</summary>
    public const string ServerScript = "start_server_bepinex.sh";

    /// <summary>The Thunderstore namespace of the maintained loader pack.</summary>
    public const string LoaderNamespace = "denikson";

    /// <summary>The Thunderstore name of the loader pack.</summary>
    public const string LoaderName = "BepInExPack_Valheim";

    /// <summary>The deprecated Thunderstore namespace that must still resolve as a loader.</summary>
    public const string LegacyLoaderNamespace = "BepInEx";

    /// <summary>The canonical package key used by profile documents.</summary>
    public static string Key(string @namespace, string name) => $"{@namespace}/{name}";

    /// <summary>Whether a package is the BepInEx loader pack rather than a plugin package.</summary>
    public static bool IsLoaderPackage(string @namespace, string name) =>
        (string.Equals(@namespace, LoaderNamespace, StringComparison.OrdinalIgnoreCase)
            || string.Equals(@namespace, LegacyLoaderNamespace, StringComparison.OrdinalIgnoreCase))
        && string.Equals(name, LoaderName, StringComparison.OrdinalIgnoreCase);
}
