namespace Re.Eco.Terraria;

/// <summary>Read-only view of tModLoader's server configuration. Passwords and other secret-bearing
/// values are redacted before they reach a payload or terminal.</summary>
public sealed record TerrariaServerConfig(
    string? File,
    IReadOnlyDictionary<string, string> Values,
    IReadOnlyList<string> Warnings)
{
    /// <summary>Whether the config names a world file.</summary>
    public bool HasWorld => Values.ContainsKey("world") && Values["world"].Length > 0;
}

/// <summary>Locates and describes the installed tModLoader server without starting it.</summary>
public static class TerrariaServer
{
    private static readonly HashSet<string> SecretKeys =
        new(StringComparer.OrdinalIgnoreCase) { "pass", "password" };

    /// <summary>Reads <c>serverconfig.txt</c> from the tModLoader install directory or the
    /// tModLoader data root. Missing/unreadable config is a warning, not an invented default.</summary>
    public static TerrariaServerConfig Read(
        TerrariaLayout layout,
        string? installDirectory)
    {
        var candidates = new[]
        {
            installDirectory is null ? null : Path.Combine(installDirectory, "serverconfig.txt"),
            Path.Combine(layout.DataRoot, "serverconfig.txt"),
        };
        var file = candidates
            .Where(path => path is not null && File.Exists(path))
            .Select(path => path!)
            .FirstOrDefault();
        if (file is null)
        {
            return new TerrariaServerConfig(
                null,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                ["No serverconfig.txt was found in the tModLoader install or data directory."]);
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        try
        {
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                var separator = line.IndexOf('=');
                if (separator <= 0)
                    continue;
                var key = line[..separator].Trim();
                var value = line[(separator + 1)..].Trim();
                if (key.Length == 0)
                    continue;
                values[key] = SecretKeys.Contains(key) ? "<redacted>" : value;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"serverconfig.txt could not be read: {exception.Message}");
        }

        if (!values.ContainsKey("world"))
            warnings.Add("No active world= line is set; the server may ask interactively.");
        return new TerrariaServerConfig(file, values, warnings);
    }

    /// <summary>The exact server entrypoint for the installed app, or null when Steam has not
    /// installed tModLoader. tModLoader ships both <c>start-tModLoaderServer.bat</c> and
    /// <c>start-tModLoaderServer.sh</c>; the platform's own script wins, and the other is a
    /// fallback when a distribution omits one. Starting it is a manual action.</summary>
    public static string? Command(string? installDirectory) =>
        Command(installDirectory, OperatingSystem.IsWindows());

    /// <summary>The platform-explicit form used by tests.</summary>
    internal static string? Command(string? installDirectory, bool windows)
    {
        if (string.IsNullOrWhiteSpace(installDirectory))
            return null;
        string[] names = windows
            ? ["start-tModLoaderServer.bat", "start-tModLoaderServer.sh"]
            : ["start-tModLoaderServer.sh", "start-tModLoaderServer.bat"];
        foreach (var name in names)
        {
            var script = Path.Combine(installDirectory, name);
            if (File.Exists(script))
                return script;
        }

        return null;
    }
}
