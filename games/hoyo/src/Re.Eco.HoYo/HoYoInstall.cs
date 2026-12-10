using Re.GameKit;

namespace Re.Eco.HoYo;

/// <summary>How the launcher came to know an install root.</summary>
public enum HoYoInstallSource
{
    /// <summary>An explicit root persisted by <c>rl &lt;game&gt; setup --game-dir</c>.</summary>
    Explicit,

    /// <summary>The documented default under Program Files.</summary>
    Default,

    /// <summary>An environment-variable fallback.</summary>
    Environment,

    /// <summary>The Steam uninstall registry entry.</summary>
    Steam,
}

/// <summary>Who owns the install. Steam installs are a separate account universe.</summary>
public enum HoYoInstallKind
{
    /// <summary>A HoYoPlay or legacy-launcher install under a normal folder.</summary>
    Owned,

    /// <summary>A Steam install; Steam owns its files, updates and account.</summary>
    Steam,
}

/// <summary>One inspected install. Identity comes from <see cref="InstallProbe"/> against the
/// descriptor's declarative layout; validation is local and read-only. A missing or malformed
/// optional vendor document is a warning, never a failure.</summary>
public sealed record HoYoInstall(
    HoYoGameDescriptor Game,
    string? Root,
    HoYoInstallKind Kind,
    HoYoInstallSource Source,
    HoYoConfig? Config,
    IReadOnlyList<string> AppInfo,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings)
{
    /// <summary>True when the install came from Steam.</summary>
    public bool IsSteam => Kind == HoYoInstallKind.Steam;

    /// <summary>True when a root is known; a Steam registry entry may name none.</summary>
    public bool Located => !string.IsNullOrWhiteSpace(Root);

    /// <summary>True when every declared structure check passed.</summary>
    public bool IsUsable => Located && Problems.Count == 0;

    /// <summary>The raw local version, or null when the client declares none.</summary>
    public string? Version => Config?.GameVersion;

    /// <summary>The executable path, when a root is known.</summary>
    public string? Executable =>
        Located ? Path.Combine(Root!, Game.ExecutableName) : null;

    /// <summary>The data folder, when a root is known.</summary>
    public string? DataDirectory =>
        Located ? Path.Combine(Root!, Game.DataDirectoryName) : null;

    /// <summary>The version document, when a root is known.</summary>
    public string? ConfigPath =>
        Located ? Path.Combine(Root!, Game.ConfigFileName) : null;

    /// <summary>The optional vendor document, when a root and a name are known.</summary>
    public string? AppInfoPath => DataDirectory is { } data && Game.AppInfoFileName is { } name
        ? Path.Combine(data, name)
        : null;

    /// <summary>Inspects an owned install root without writing or fetching anything.</summary>
    public static HoYoInstall Inspect(
        HoYoGameDescriptor game,
        string root,
        HoYoInstallKind kind,
        HoYoInstallSource source)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.Trim()));
        var probe = InstallProbe.Inspect(full, game.ProbeLayout);
        var problems = new List<string>(probe.Problems);
        var warnings = new List<string>();
        var appInfo = new List<string>();
        HoYoConfig? config = null;

        if (Directory.Exists(full))
        {
            var configPath = Path.Combine(full, game.ConfigFileName);
            if (File.Exists(configPath))
            {
                if (!HoYoConfig.TryReadFile(configPath, out config, out var error))
                {
                    problems.Add(error ?? $"{game.ConfigFileName} could not be read.");
                }
                else
                {
                    if (!config!.HasSection("General"))
                    {
                        problems.Add($"{game.ConfigFileName} has no [General] section.");
                    }
                    else if (string.IsNullOrWhiteSpace(config.GameVersion))
                    {
                        problems.Add($"{game.ConfigFileName} has no [General] game_version.");
                    }
                }
            }

            if (game.AppInfoFileName is { } appInfoName)
            {
                var appInfoPath = Path.Combine(Path.Combine(full, game.DataDirectoryName), appInfoName);
                if (File.Exists(appInfoPath))
                {
                    try
                    {
                        appInfo.AddRange(File.ReadAllLines(appInfoPath));
                        if (appInfo.Count != 2
                            || appInfo.Any(line => string.IsNullOrWhiteSpace(line)))
                        {
                            warnings.Add(
                                $"{game.DataDirectoryName}/{appInfoName} does not have the "
                                + "expected two non-empty lines; the client may still start, but "
                                + "this is not the documented layout.");
                        }
                    }
                    catch (Exception exception) when (
                        exception is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add(
                            $"{game.DataDirectoryName}/{appInfoName} could not be read: "
                            + exception.Message);
                    }
                }
                else
                {
                    warnings.Add(
                        $"{game.DataDirectoryName}/{appInfoName} is absent; the vendor document "
                        + "does not decide whether the client can start.");
                }
            }
        }

        return new HoYoInstall(
            game,
            full,
            kind,
            source,
            config,
            appInfo,
            problems,
            warnings);
    }

    /// <summary>A Steam install named by its uninstall entry, whose location may be unknown.</summary>
    public static HoYoInstall Steam(HoYoGameDescriptor game, string? root)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (string.IsNullOrWhiteSpace(root))
        {
            return new HoYoInstall(
                game,
                null,
                HoYoInstallKind.Steam,
                HoYoInstallSource.Steam,
                null,
                [],
                [],
                ["The Steam uninstall entry has no InstallLocation, so the local client version "
                    + "cannot be read."]);
        }

        var inspected = Inspect(
            game, root.Trim(), HoYoInstallKind.Steam, HoYoInstallSource.Steam);
        return inspected with
        {
            Warnings =
            [
                .. inspected.Warnings,
                "Steam owns this install; its files, updates and account are Steam's, not Rook's.",
            ],
        };
    }
}
