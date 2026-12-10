namespace Re.Eco.Honkai;

/// <summary>The read-only result of one discovery pass. <see cref="Install"/> is a located install,
/// including an explicit root whose files later went missing and a Steam entry without a path; a
/// caller that needs a runnable client asks <see cref="Ready"/>.</summary>
public sealed record HonkaiDiscoveryResult(
    HonkaiInstall? Install,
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

/// <summary>Finds the game without inventing a path. An explicit root wins and is never replaced by
/// a fallback; without one, the documented Program Files roots are probed, then
/// <c>RL_HONKAI_DIR</c>, then the Steam uninstall entry. Nothing is fetched or written.</summary>
public sealed class HonkaiDiscovery(
    IHonkaiPlatform platform,
    HonkaiSettingsStore settings,
    string? gameDirectoryOverride = null,
    string? launcherDirectoryOverride = null)
{
    private readonly IHonkaiPlatform _platform =
        platform ?? throw new ArgumentNullException(nameof(platform));
    private readonly HonkaiSettingsStore _settings =
        settings ?? throw new ArgumentNullException(nameof(settings));
    private readonly string? _gameDirectoryOverride =
        string.IsNullOrWhiteSpace(gameDirectoryOverride) ? null : gameDirectoryOverride.Trim();
    private readonly string? _launcherDirectoryOverride =
        string.IsNullOrWhiteSpace(launcherDirectoryOverride)
            ? null
            : launcherDirectoryOverride.Trim();

    /// <summary>Reads local settings and files; never touches the network.</summary>
    public async Task<HonkaiDiscoveryResult> DiscoverAsync(CancellationToken ct = default)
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
                return new HonkaiDiscoveryResult(
                    null, explicitRoot, null, searched, problems);
            }

            var install = HonkaiInstall.Inspect(
                explicitRoot, HonkaiInstallKind.Owned, HonkaiInstallSource.Explicit);
            AddProblems(problems, install);
            return new HonkaiDiscoveryResult(
                install, explicitRoot, null, searched, problems);
        }

        foreach (var candidate in DefaultRoots())
        {
            ct.ThrowIfCancellationRequested();
            if (searched.Contains(candidate, StringComparer.Ordinal))
                continue;
            searched.Add(candidate);
            if (!Directory.Exists(candidate))
                continue;

            var install = HonkaiInstall.Inspect(
                candidate, HonkaiInstallKind.Owned, HonkaiInstallSource.Default);
            if (install.IsUsable || LooksLikeAnInstall(candidate))
            {
                AddProblems(problems, install);
                return new HonkaiDiscoveryResult(install, null, null, searched, problems);
            }

            AddProblems(problems, install);
        }

        var environmentRoot = _gameDirectoryOverride
            ?? _platform.GetEnvironmentVariable("RL_HONKAI_DIR");
        if (!string.IsNullOrWhiteSpace(environmentRoot))
        {
            var root = environmentRoot.Trim();
            if (!searched.Contains(root, StringComparer.Ordinal))
            {
                searched.Add(root);
                if (Directory.Exists(root))
                {
                    var install = HonkaiInstall.Inspect(
                        root, HonkaiInstallKind.Owned, HonkaiInstallSource.Environment);
                    if (install.IsUsable || LooksLikeAnInstall(root))
                    {
                        AddProblems(problems, install);
                        return new HonkaiDiscoveryResult(
                            install, null, null, searched, problems);
                    }

                    AddProblems(problems, install);
                }
                else
                {
                    problems.Add(
                        $"RL_HONKAI_DIR points at '{root}', which does not exist.");
                }
            }
        }

        if (_platform.IsWindows
            && _platform.MachineRegistryKeyExists(HonkaiIdentity.SteamRegistryKey))
        {
            var steamRoot = _platform.ReadMachineRegistryString(
                HonkaiIdentity.SteamRegistryKey, "InstallLocation");
            var install = HonkaiInstall.Steam(steamRoot);
            if (steamRoot is { Length: > 0 })
                searched.Add(steamRoot.Trim());
            problems.AddRange(install.Problems);
            return new HonkaiDiscoveryResult(
                install,
                null,
                string.IsNullOrWhiteSpace(steamRoot) ? null : steamRoot.Trim(),
                searched,
                problems);
        }

        return new HonkaiDiscoveryResult(null, null, null, searched, problems);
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
            if (string.IsNullOrWhiteSpace(programFiles))
                continue;
            yield return HonkaiIdentity.LegacyDefaultRoot(programFiles);
            yield return HonkaiIdentity.DefaultRoot(programFiles);
        }
    }

    private static void AddProblems(List<string> problems, HonkaiInstall install) =>
        problems.AddRange(install.Problems);

    /// <summary>A default or environment root only counts when at least one declared marker is
    /// present; an unrelated existing folder is not silently adopted as a damaged install.</summary>
    private static bool LooksLikeAnInstall(string root) =>
        File.Exists(Path.Combine(root, HonkaiIdentity.ExecutableName))
        || Directory.Exists(Path.Combine(root, HonkaiIdentity.DataDirectoryName))
        || File.Exists(Path.Combine(root, HonkaiIdentity.ConfigFileName));
}
