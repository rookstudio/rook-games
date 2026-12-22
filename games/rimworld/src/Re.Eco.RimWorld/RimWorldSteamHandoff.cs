using System.Globalization;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.RimWorld;

/// <summary>Builds the declared host handoff requests RimWorld uses instead of starting Steam
/// directly. Game-argument launches and Workshop downloads name the store-app launchable; a launch
/// without arguments uses Steam's documented <c>steam://run/&lt;appid&gt;</c> URI. Both names match
/// <c>sandbox.grants.json</c>.</summary>
public static class RimWorldSteamHandoff
{
    /// <summary>The declared store-app launchable grant name.</summary>
    public const string StoreAppLaunchable = "rimworld-steam";

    /// <summary>The declared external-uri launchable grant name.</summary>
    public const string UriLaunchable = "rimworld-steam-uri";

    /// <summary>The declared external URI scheme.</summary>
    public const string SteamScheme = "steam";

    private const string FlatpakId = "com.valvesoftware.Steam";

    /// <summary>The argument-free launch request, using Valve's documented <c>steam://run</c>
    /// URI instead of starting the client with an argument.</summary>
    public static ExternalHandoffRequest LaunchUri(uint appId) =>
        new(
            $"steam://run/{appId.ToString(CultureInfo.InvariantCulture)}",
            Scheme: SteamScheme,
            Name: UriLaunchable);

    /// <summary>Launches a game through the Steam client with explicit game arguments. Steam's
    /// URL form does not reliably carry arguments, so this stays on the client's
    /// <c>-applaunch</c> front end and names the store-app launchable.</summary>
    public static ExternalHandoffRequest LaunchExecutable(
        SteamEnvironment environment,
        uint appId,
        IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(arguments);
        return new ExternalHandoffRequest(
            environment.Executable,
            Arguments:
            [
                .. Prefix(environment),
                "-applaunch",
                appId.ToString(CultureInfo.InvariantCulture),
                .. arguments,
            ],
            Name: StoreAppLaunchable);
    }

    /// <summary>Asks the Steam client to download the named Workshop items.</summary>
    public static ExternalHandoffRequest DownloadWorkshop(
        SteamEnvironment environment,
        uint appId,
        IReadOnlyList<ulong> itemIds)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(itemIds);
        var app = appId.ToString(CultureInfo.InvariantCulture);
        var arguments = new List<string>();
        arguments.AddRange(Prefix(environment));
        foreach (var id in itemIds.Distinct())
        {
            arguments.Add("+workshop_download_item");
            arguments.Add(app);
            arguments.Add(id.ToString(CultureInfo.InvariantCulture));
        }
        return new ExternalHandoffRequest(
            environment.Executable,
            Arguments: arguments,
            Name: StoreAppLaunchable);
    }

    /// <summary>A bounded, non-empty description of a refused handoff.</summary>
    public static string ErrorText(ExternalHandoffResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!string.IsNullOrWhiteSpace(result.Error))
            return result.Error;
        if (!string.IsNullOrWhiteSpace(result.ErrorCode))
            return result.ErrorCode;
        return "The operating system refused the handoff.";
    }

    private static IReadOnlyList<string> Prefix(SteamEnvironment environment) =>
        environment.IsFlatpak ? ["run", FlatpakId] : [];
}
