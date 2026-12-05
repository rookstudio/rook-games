using System.Globalization;

namespace Re.Eco.Drg;

/// <summary>Fixed Steam and on-disk identity for Deep Rock Galactic. The game is a Windows UE4
/// build; on Linux Steam runs it through Proton, so Steam is the only supported launcher.</summary>
public static class DrgSteam
{
    /// <summary>The Steam application id.</summary>
    public const uint AppId = 548430;

    /// <summary>The display name Steam uses.</summary>
    public const string DisplayName = "Deep Rock Galactic";

    /// <summary>The folder Steam creates under <c>steamapps/common</c>.</summary>
    public const string InstallDirectoryName = "Deep Rock Galactic";

    /// <summary>The Windows executable relative to the install directory.</summary>
    public const string Executable = "FSD/Binaries/Win64/FSD-Win64-Shipping.exe";

    /// <summary>The main content pak relative to the install directory.</summary>
    public const string MainPak = "FSD/Content/Paks/FSD-WindowsNoEditor.pak";

    /// <summary>The patch pak the integrator writes next to the main pak.</summary>
    public const string ModsPak = "FSD/Content/Paks/mods_P.pak";

    /// <summary>The proxy DLL Mint installs. Rook installs its bundled build here, replaces a
    /// foreign copy only with <c>--force</c>, and removes only a byte-identical copy.</summary>
    public const string MintHookDll = "FSD/Binaries/Win64/x3daudio1_7.dll";

    /// <summary>The hook's log, written next to the proxy DLL by the native integration.</summary>
    public const string MintHookLog = "FSD/Binaries/Win64/mint_hook.log";

    /// <summary>The game's own local-mod testing folder; it is deliberately not used by Rook.</summary>
    public const string LocalMods = "FSD/Mods";

    /// <summary>Process names Proton and Windows expose for a running DRG client.</summary>
    public static readonly IReadOnlyList<string> ProcessNames =
    [
        "FSD-Win64-Shipping",
        "FSD-Win64-Shipping.exe",
        // Linux truncates /proc/<pid>/comm to 15 bytes, which is what Proton exposes.
        "FSD-Win64-Shipp",
        "FSD-WinGDK-Shipping",
        "FSD-WinGDK-Shipping.exe",
        "FSD-WinGDK-Ship",
    ];

    /// <summary>Formats the Steam app id for a launch environment.</summary>
    public static string EnvironmentId =>
        AppId.ToString(CultureInfo.InvariantCulture);
}
