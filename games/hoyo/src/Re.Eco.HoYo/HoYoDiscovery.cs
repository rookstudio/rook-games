namespace Re.Eco.HoYo;

/// <summary>The read-only result of one discovery pass. <see cref="Install"/> is a located install,
/// including an explicit root whose files later went missing and a Steam entry without a path; a
/// caller that needs a runnable client asks <see cref="Ready"/>.</summary>
public sealed record HoYoDiscoveryResult(
    HoYoInstall? Install,
    string? ExplicitRoot,
    string? SteamRoot,
    IReadOnlyList<string> Searched,
    IReadOnlyList<string> Problems)
{
    /// <summary>True when some install was located.</summary>
    public bool Found => Install is not null;

    /// <summary>True when the located install passed every declared structure check.</summary>
    public bool Ready => Install is { IsUsable: true };

    /// <summary>True when the located install is a Steam install.</summary>
    public bool Steam => Install?.IsSteam == true;
}

/// <summary>Finds one game without inventing a path. An explicit root wins and is never replaced by
/// a fallback; without one, the descriptor's documented Program Files roots are probed, then its
/// environment variable, then the Steam uninstall entry when the descriptor names an app id.
/// Nothing is fetched or written.</summary>
public sealed class HoYoDiscovery(
    HoYoGameDescriptor game,
    IHoYoPlatform platform,
    HoYoSettingsStore settings,
    string? gameDirectoryOverride = null,
    string? launcherDirectoryOverride = null)
{
    private readonly HoYoGameDescriptor _game =
        game ?? throw new ArgumentNullException(nameof(game));
    private readonly IHoYoPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly HoYoSettingsStore _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly string? _gameDirectoryOverride =
        string.IsNullOrWhiteSpace(gameDirectoryOverride) ? null : gameDirectoryOverride.Trim();
    private readonly string? _launcherDirectoryOverride =
        string.IsNullOrWhiteSpace(launcherDirectoryOverride)
            ? null
            : launcherDirectoryOverride.Trim();

    /// <summary>Reads local settings and files; never touches the network.</summary>
    public async Task<HoYoDiscoveryResult> DiscoverAsync(CancellationToken ct = default)
    {
        var document = await _settings.ReadAsync(ct).ConfigureAwait(false);
        var searched = new List<string>();
        var problems = new List<string>();

        if (!string.IsNullOrWhiteSpace(document.GameDirectory))
        {
            var explicitRoot = document.GameDirectory.Trim();
            searched.Add(explicitRoot);
            if (!Directory.Exists(explicitRoot))
            {
                problems.Add(
                    $"The saved game directory '{explicitRoot}' does not exist; it is not "
                    + "replaced by a guessed default.");
                return new HoYoDiscoveryResult(null, explicitRoot, null, searched, problems);
            }

            var install = HoYoInstall.Inspect(
                _game, explicitRoot, HoYoInstallKind.Owned, HoYoInstallSource.Explicit);
            problems.AddRange(install.Problems);
            return new HoYoDiscoveryResult(install, explicitRoot, null, searched, problems);
        }

        foreach (var candidate in DefaultRoots())
        {
            ct.ThrowIfCancellationRequested();
            if (searched.Contains(candidate, StringComparer.Ordinal))
                continue;
            searched.Add(candidate);
            if (!Directory.Exists(candidate))
                continue;

            var install = HoYoInstall.Inspect(
                _game, candidate, HoYoInstallKind.Owned, HoYoInstallSource.Default);
            if (install.IsUsable || LooksLikeAnInstall(candidate))
            {
                problems.AddRange(install.Problems);
                return new HoYoDiscoveryResult(install, null, null, searched, problems);
            }

            problems.AddRange(install.Problems);
        }

        var environmentRoot = _gameDirectoryOverride
            ?? _platform.GetEnvironmentVariable(_game.GameDirectoryVariable);
        if (!string.IsNullOrWhiteSpace(environmentRoot))
        {
            var root = environmentRoot.Trim();
            if (!searched.Contains(root, StringComparer.Ordinal))
            {
                searched.Add(root);
                if (Directory.Exists(root))
                {
                    var install = HoYoInstall.Inspect(
                        _game, root, HoYoInstallKind.Owned, HoYoInstallSource.Environment);
                    if (install.IsUsable || LooksLikeAnInstall(root))
                    {
                        problems.AddRange(install.Problems);
                        return new HoYoDiscoveryResult(install, null, null, searched, problems);
                    }

                    problems.AddRange(install.Problems);
                }
                else
                {
                    problems.Add(
                        $"{_game.GameDirectoryVariable} points at '{root}', which does not exist.");
                }
            }
        }

        if (_game.SteamRegistryKey is { } registryKey
            && _platform.IsWindows
            && _platform.MachineRegistryKeyExists(registryKey))
        {
            var steamRoot = _platform.ReadMachineRegistryString(registryKey, "InstallLocation");
            var install = HoYoInstall.Steam(_game, steamRoot);
            if (steamRoot is { Length: > 0 })
                searched.Add(steamRoot.Trim());
            problems.AddRange(install.Problems);
            return new HoYoDiscoveryResult(
                install,
                null,
                string.IsNullOrWhiteSpace(steamRoot) ? null : steamRoot.Trim(),
                searched,
                problems);
        }

        return new HoYoDiscoveryResult(null, null, null, searched, problems);
    }

    /// <summary>The HYP launcher root candidates, in the order the platform documents them.</summary>
    public IEnumerable<string> LauncherRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configured = _launcherDirectoryOverride
            ?? _platform.GetEnvironmentVariable("RL_HOYOPLAY_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var root = configured.Trim();
            if (seen.Add(root))
                yield return root;
        }

        foreach (var programFiles in new[] { _platform.ProgramFiles, _platform.ProgramFilesX86 })
        {
            if (string.IsNullOrWhiteSpace(programFiles))
                continue;
            var root = Path.Combine(programFiles, "HoYoPlay");
            if (seen.Add(root))
                yield return root;
        }

        if (!string.IsNullOrWhiteSpace(_platform.LocalAppData))
        {
            foreach (var suffix in new[] { "Programs", string.Empty })
            {
                var root = suffix.Length == 0
                    ? Path.Combine(_platform.LocalAppData, "HoYoPlay")
                    : Path.Combine(_platform.LocalAppData, suffix, "HoYoPlay");
                if (seen.Add(root))
                    yield return root;
            }
        }
    }

    private IEnumerable<string> DefaultRoots()
    {
        if (!_platform.IsWindows)
            yield break;

        foreach (var programFiles in new[] { _platform.ProgramFiles, _platform.ProgramFilesX86 })
        {
            foreach (var root in _game.DefaultRoots(programFiles))
                yield return root;
        }
    }

    /// <summary>A default or environment root only counts when at least one declared marker is
    /// present; an unrelated existing folder is not silently adopted as a damaged install.</summary>
    private bool LooksLikeAnInstall(string root) =>
        File.Exists(Path.Combine(root, _game.ExecutableName))
        || Directory.Exists(Path.Combine(root, _game.DataDirectoryName))
        || File.Exists(Path.Combine(root, _game.ConfigFileName));
}
