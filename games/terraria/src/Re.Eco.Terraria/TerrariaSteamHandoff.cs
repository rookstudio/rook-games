using System.Globalization;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Terraria;

/// <summary>Builds the host-owned external handoff requests Terraria uses instead of spawning
/// Steam directly. Argument-free install and launch actions travel as declared <c>steam://</c>
/// URIs; actions that need client arguments use the declared store-app executables. Successful
/// handoffs are reported with no launcher-owned exit code.</summary>
internal static class TerrariaSteamHandoff
{
    internal const string SteamUriName = "steam-uri";
    internal const string VanillaStoreAppName = "terraria-vanilla-steam";
    internal const string TModLoaderStoreAppName = "terraria-tmodloader-steam";

    private const string FlatpakId = "com.valvesoftware.Steam";

    /// <summary>The declared store-app launchable name for one app id.</summary>
    public static string StoreAppName(uint appId) => appId switch
    {
        TerrariaSteam.VanillaAppId => VanillaStoreAppName,
        TerrariaSteam.TModLoaderAppId => TModLoaderStoreAppName,
        _ => TModLoaderStoreAppName,
    };

    /// <summary>Requests installing one app through Steam's direct-install deep link.</summary>
    public static ExternalHandoffRequest Install(uint appId) =>
        Uri(appId, "install");

    /// <summary>Requests launching one app. With explicit arguments Steam's documented install
    /// front end is used through the declared store-app executable; without arguments the
    /// documented <c>steam://run</c> URI is used.</summary>
    public static ExternalHandoffRequest Launch(
        SteamEnvironment environment,
        uint appId,
        IReadOnlyList<string>? arguments)
    {
        if (arguments is null or { Count: 0 })
            return Uri(appId, "run");
        return StoreLaunch(environment, appId, arguments);
    }

    internal static ExternalHandoffRequest StoreLaunch(
        SteamEnvironment environment, uint appId, IReadOnlyList<string> arguments)
    {
        var args = new List<string>(2 + arguments.Count)
        {
            "-applaunch",
            appId.ToString(CultureInfo.InvariantCulture),
        };
        args.AddRange(arguments);
        return StoreApp(environment, appId, args);
    }

    /// <summary>Requests downloading Workshop items through the Steam client's undocumented
    /// owner-consented command. Each item uses <c>+workshop_download_item</c> with its app id.</summary>
    public static ExternalHandoffRequest DownloadWorkshop(
        SteamEnvironment environment,
        uint appId,
        IReadOnlyList<ulong> itemIds)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        var args = new List<string>();
        foreach (var itemId in itemIds.Distinct())
        {
            args.Add("+workshop_download_item");
            args.Add(appId.ToString(CultureInfo.InvariantCulture));
            args.Add(itemId.ToString(CultureInfo.InvariantCulture));
        }
        return StoreApp(environment, appId, args);
    }

    /// <summary>Maps one host handoff result into the typed Steam outcome the product payload
    /// carries. A started handoff has no launcher-owned exit code.</summary>
    public static SteamCommandResult ToSteamCommandResult(ExternalHandoffResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Started
            ? new SteamCommandResult(true, null, string.Empty, string.Empty)
            : new SteamCommandResult(
                false,
                null,
                string.Empty,
                string.IsNullOrWhiteSpace(result.Error)
                    ? result.ErrorCode ?? "Steam did not accept the request."
                    : result.Error);
    }

    private static ExternalHandoffRequest Uri(uint appId, string action) =>
        new(
            $"steam://{action}/{appId.ToString(CultureInfo.InvariantCulture)}",
            Scheme: "steam",
            Name: SteamUriName);

    private static ExternalHandoffRequest StoreApp(
        SteamEnvironment environment,
        uint appId,
        IReadOnlyList<string> arguments)
    {
        var args = new List<string>(arguments.Count + 2);
        if (environment.IsFlatpak)
        {
            args.Add("run");
            args.Add(FlatpakId);
        }
        args.AddRange(arguments);
        return new ExternalHandoffRequest(
            ResolveExecutable(environment),
            Arguments: args,
            Name: StoreAppName(appId));
    }

    private static string ResolveExecutable(SteamEnvironment environment)
    {
        // Prefer a client wrapper under the Steam root so a guest's declared read-only Steam
        // root grants cover the executable. Hosts may otherwise resolve /usr/bin/steam or PATH,
        // which is outside a module's roots.
        var root = environment.Root;
        var candidate = Path.Combine(
            root, OperatingSystem.IsWindows() ? "steam.exe" : "steam.sh");
        if (File.Exists(candidate))
            return Path.GetFullPath(candidate);
        if (Path.IsPathFullyQualified(environment.Executable))
        {
            try
            {
                var full = Path.GetFullPath(environment.Executable);
                var relative = Path.GetRelativePath(Path.GetFullPath(root), full);
                if (relative != ".."
                    && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative))
                {
                    return full;
                }
            }
            catch (ArgumentException)
            {
            }
        }
        return environment.Executable;
    }
}
