namespace Re.Eco.Honkai;

/// <summary>How the launcher came to know an install root.</summary>
public enum HonkaiInstallSource
{
    /// <summary>An explicit root persisted by <c>rl honkai setup --game-dir</c>.</summary>
    Explicit,

    /// <summary>The documented default under Program Files.</summary>
    Default,

    /// <summary>The <c>RL_HONKAI_DIR</c> fallback.</summary>
    Environment,

    /// <summary>The Steam uninstall registry entry.</summary>
    Steam,
}

/// <summary>Who owns the install. Steam installs are a separate account universe.</summary>
public enum HonkaiInstallKind
{
    /// <summary>A HoYoPlay or legacy-launcher install under a normal folder.</summary>
    Owned,

    /// <summary>A Steam install; Steam owns its files, updates and account.</summary>
    Steam,
}

/// <summary>One inspected install. Validation is local and read-only: the executable must exist and
/// exceed 64 KiB, <c>BH3_Data</c> must exist, and <c>config.ini</c> must parse with a present
/// version. A missing or malformed <c>app.info</c> is a warning, never a failure.</summary>
public sealed record HonkaiInstall(
    string? Root,
    HonkaiInstallKind Kind,
    HonkaiInstallSource Source,
    HonkaiConfig? Config,
    IReadOnlyList<string> AppInfo,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings)
{
    /// <summary>True when the install came from Steam.</summary>
    public bool IsSteam => Kind == HonkaiInstallKind.Steam;

    /// <summary>True when a root is known; a Steam registry entry may name none.</summary>
    public bool Located => !string.IsNullOrWhiteSpace(Root);

    /// <summary>True when every declared structure check passed.</summary>
    public bool IsUsable => Located && Problems.Count == 0;

    /// <summary>The raw local version, or null when the client declares none.</summary>
    public string? Version => Config?.GameVersion;

    /// <summary>The executable path, when a root is known.</summary>
    public string? Executable => Located ? Path.Combine(Root!, HonkaiIdentity.ExecutableName) : null;

    /// <summary>The data folder, when a root is known.</summary>
    public string? DataDirectory =>
        Located ? Path.Combine(Root!, HonkaiIdentity.DataDirectoryName) : null;

    /// <summary>The version document, when a root is known.</summary>
    public string? ConfigPath =>
        Located ? Path.Combine(Root!, HonkaiIdentity.ConfigFileName) : null;

    /// <summary>The vendor document, when a root is known.</summary>
    public string? AppInfoPath => DataDirectory is { } data
        ? Path.Combine(data, HonkaiIdentity.AppInfoFileName)
        : null;

    /// <summary>Inspects an owned install root without writing or fetching anything.</summary>
    public static HonkaiInstall Inspect(
        string root,
        HonkaiInstallKind kind,
        HonkaiInstallSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var full = Path.GetFullPath(root.Trim());
        var problems = new List<string>();
        var warnings = new List<string>();
        var appInfo = new List<string>();
        HonkaiConfig? config = null;

        if (!Directory.Exists(full))
        {
            problems.Add($"The install directory '{full}' does not exist.");
        }
        else
        {
            var executable = Path.Combine(full, HonkaiIdentity.ExecutableName);
            if (!File.Exists(executable))
            {
                problems.Add($"{HonkaiIdentity.ExecutableName} is missing from '{full}'.");
            }
            else
            {
                try
                {
                    var bytes = new FileInfo(executable).Length;
                    if (bytes <= HonkaiIdentity.MinimumExecutableBytes)
                    {
                        problems.Add(
                            $"{HonkaiIdentity.ExecutableName} is {bytes} bytes; a real client is "
                            + $"larger than {HonkaiIdentity.MinimumExecutableBytes} bytes.");
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    problems.Add(
                        $"{HonkaiIdentity.ExecutableName} could not be inspected: "
                        + exception.Message);
                }
            }

            var data = Path.Combine(full, HonkaiIdentity.DataDirectoryName);
            if (!Directory.Exists(data))
                problems.Add($"{HonkaiIdentity.DataDirectoryName}/ is missing from '{full}'.");

            var configPath = Path.Combine(full, HonkaiIdentity.ConfigFileName);
            if (!File.Exists(configPath))
            {
                problems.Add($"{HonkaiIdentity.ConfigFileName} is missing from '{full}'.");
            }
            else if (!HonkaiConfig.TryReadFile(configPath, out config, out var error))
            {
                problems.Add(error ?? $"{HonkaiIdentity.ConfigFileName} could not be read.");
            }
            else
            {
                if (!config!.HasSection("General"))
                {
                    problems.Add(
                        $"{HonkaiIdentity.ConfigFileName} has no [General] section.");
                }
                else if (string.IsNullOrWhiteSpace(config.GameVersion))
                {
                    problems.Add(
                        $"{HonkaiIdentity.ConfigFileName} has no [General] game_version.");
                }
            }

            var appInfoPath = Path.Combine(data, HonkaiIdentity.AppInfoFileName);
            if (File.Exists(appInfoPath))
            {
                try
                {
                    appInfo.AddRange(File.ReadAllLines(appInfoPath));
                    if (appInfo.Count != 2
                        || appInfo.Any(line => string.IsNullOrWhiteSpace(line)))
                    {
                        warnings.Add(
                            $"{HonkaiIdentity.DataDirectoryName}/"
                            + $"{HonkaiIdentity.AppInfoFileName} does not have the expected two "
                            + "non-empty lines; the client may still start, but this is not the "
                            + "documented layout.");
                    }
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    warnings.Add(
                        $"{HonkaiIdentity.DataDirectoryName}/"
                        + $"{HonkaiIdentity.AppInfoFileName} could not be read: "
                        + exception.Message);
                }
            }
            else
            {
                warnings.Add(
                    $"{HonkaiIdentity.DataDirectoryName}/"
                    + $"{HonkaiIdentity.AppInfoFileName} is absent; the vendor document does not "
                    + "decide whether the client can start.");
            }
        }

        return new HonkaiInstall(
            full,
            kind,
            source,
            config,
            appInfo,
            problems,
            warnings);
    }

    /// <summary>A Steam install named by its uninstall entry, whose location may be unknown.</summary>
    public static HonkaiInstall Steam(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return new HonkaiInstall(
                null,
                HonkaiInstallKind.Steam,
                HonkaiInstallSource.Steam,
                null,
                [],
                [],
                ["The Steam uninstall entry has no InstallLocation, so the local client version "
                    + "cannot be read."]);
        }

        var inspected = Inspect(root.Trim(), HonkaiInstallKind.Steam, HonkaiInstallSource.Steam);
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
