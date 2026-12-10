namespace Re.Eco.Honkai;

/// <summary>Stable identities and public endpoints for Honkai Impact 3rd. Nothing here is a
/// credential: the HYP endpoint is public and the per-response package password is never used.</summary>
public static class HonkaiIdentity
{
    /// <summary>The platform ecosystem id shared by the game status and update capabilities.</summary>
    public const string EcosystemId = "eco:honkai";

    /// <summary>The display name every surface shows.</summary>
    public const string DisplayName = "Honkai Impact 3rd";

    /// <summary>The Steam application id; Steam installs are a separate account universe.</summary>
    public const string SteamAppId = "1671200";

    /// <summary>The Steam hand-off URL that starts the installed client.</summary>
    public const string SteamRunUrl = "steam://rungameid/1671200";

    /// <summary>The uninstall registry key Steam writes for the game.</summary>
    public const string SteamRegistryKey =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1671200";

    /// <summary>The game executable relative to the install root.</summary>
    public const string ExecutableName = "BH3.exe";

    /// <summary>The game data folder relative to the install root.</summary>
    public const string DataDirectoryName = "BH3_Data";

    /// <summary>The version document relative to the install root.</summary>
    public const string ConfigFileName = "config.ini";

    /// <summary>The vendor document inside <see cref="DataDirectoryName"/>.</summary>
    public const string AppInfoFileName = "app.info";

    /// <summary>The HYP branch id of the global HI3 client, the only supported branch.</summary>
    public const string SupportedBranchId = "5TIVvvcwtM";

    /// <summary>The business id that accompanies <see cref="SupportedBranchId"/>.</summary>
    public const string SupportedBranchBiz = "bh3_global";

    /// <summary>The public HoYoPlay launcher id used by the branch endpoint.</summary>
    public const string LauncherId = "VYTpXlbWo8";

    /// <summary>The public endpoint that lists HYP game branches.</summary>
    public const string GameBranchesUrl =
        "https://sg-hyp-api.hoyoverse.com/hyp/hyp-connect/api/getGameBranches"
        + "?launcher_id=VYTpXlbWo8&language=en-us";

    /// <summary>The command that hands an update to the official launcher.</summary>
    public const string ExternalUpdateCommand = "rl honkai update open";

    /// <summary>The smallest plausible client executable; smaller files are stubs or damage.</summary>
    public const long MinimumExecutableBytes = 64 * 1024;

    /// <summary>The documented legacy launcher default install root.</summary>
    public static string LegacyDefaultRoot(string programFiles) =>
        Path.Combine(programFiles, "Honkai Impact 3rd glb", "Games");

    /// <summary>The documented second default install root.</summary>
    public static string DefaultRoot(string programFiles) =>
        Path.Combine(programFiles, "Honkai Impact 3rd", "Games");

    /// <summary>The user-data folder the game creates on its first run.</summary>
    public static string UserDataRoot(string localAppData) =>
        Path.Combine(localAppData, "Low", "miHoYo", "Honkai Impact 3rd");
}
