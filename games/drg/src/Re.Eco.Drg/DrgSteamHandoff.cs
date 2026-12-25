using System.Globalization;
using Re.Platform;
using Re.Steam;

namespace Re.Eco.Drg;

/// <summary>Builds the exact host-owned external handoff requests DRG uses instead of starting the
/// Steam client directly. Argument-free install and play actions are declared <c>steam://</c> URIs
/// using the <c>steam-uri</c> launchable; a play with arguments names the <c>drg-steam</c>
/// store-app launchable and uses the Steam client's <c>-applaunch</c> front end.</summary>
public static class DrgSteamHandoff
{
    /// <summary>The declared store-app launchable grant name for DRG.</summary>
    public const string StoreAppLaunchable = "drg-steam";

    /// <summary>The declared external-uri launchable grant name.</summary>
    public const string UriLaunchable = "steam-uri";

    /// <summary>The Steam URI scheme declared by the module's launchable grant.</summary>
    public const string SteamScheme = "steam";

    private const string FlatpakId = "com.valvesoftware.Steam";

    /// <summary>Asks Steam to install the app through its direct-install deep link.</summary>
    public static ExternalHandoffRequest Install(uint appId) =>
        UriRequest($"steam://install/{appId.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>Asks Steam to launch the app. Without arguments a documented <c>steam://run</c>
    /// URI is handed off; with arguments the Steam client's <c>-applaunch</c> front end is used
    /// through the declared store-app launchable.</summary>
    public static ExternalHandoffRequest Launch(
        SteamEnvironment? environment,
        uint appId,
        IReadOnlyList<string>? arguments)
    {
        if (arguments is null or { Count: 0 })
            return UriRequest($"steam://run/{appId.ToString(CultureInfo.InvariantCulture)}");
        return StoreLaunch(environment, appId, arguments);
    }

    /// <summary>Builds the exact Steam process for a host-reviewed store launch, even without flags.</summary>
    public static ExternalHandoffRequest StoreLaunch(
        SteamEnvironment? environment, uint appId, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var args = new List<string>(arguments.Count + 4);
        if (environment.IsFlatpak)
        {
            args.Add("run");
            args.Add(FlatpakId);
        }
        args.Add("-applaunch");
        args.Add(appId.ToString(CultureInfo.InvariantCulture));
        args.AddRange(arguments);
        return new ExternalHandoffRequest(
            ResolveExecutable(environment),
            Arguments: args,
            Name: arguments is ["-disablemodding"] ? "drg-steam-unmodded" : StoreAppLaunchable);
    }

    /// <summary>Renders the request's preview command shape.</summary>
    public static string Display(ExternalHandoffRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var parts = new List<string>(1 + (request.Arguments?.Count ?? 0))
        {
            Quote(request.Target),
        };
        if (request.Arguments is { Count: > 0 } arguments)
            parts.AddRange(arguments.Select(Quote));
        return string.Join(' ', parts);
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

    private static ExternalHandoffRequest UriRequest(string target) =>
        new(target, Scheme: SteamScheme, Name: UriLaunchable);

    private static string ResolveExecutable(SteamEnvironment environment)
    {
        // Prefer a client wrapper under the Steam root so a guest's declared read-only Steam
        // root grants cover the executable. Hosts may otherwise resolve a launcher outside a
        // module's roots.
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

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}
