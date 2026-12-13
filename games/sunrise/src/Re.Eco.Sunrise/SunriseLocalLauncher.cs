namespace Re.Eco.Sunrise;

using Re.GameKit;
using Re.Product;

/// <summary>The launcher state <c>rl</c> owns itself: installed builds and local instances. No
/// <c>sunrise-launcher</c> executable is consulted, and no account token is stored here.</summary>
public sealed class SunriseLocalLauncher(
    SunriseLayout layout,
    SunriseState state,
    SunriseInstaller installer,
    IPlayStats? stats = null) : ISunriseLauncher
{
    /// <inheritdoc />
    public string Executable => layout.Root;

    /// <inheritdoc />
    public async Task<SunriseStatus> StatusAsync(CancellationToken ct)
    {
        var instances = await InstancesAsync(ct).ConfigureAwait(false);
        var versions = await VersionsAsync(includeAvailable: false, ct).ConfigureAwait(false);
        var accounts = await AccountsAsync(ct).ConfigureAwait(false);
        return new SunriseStatus(
            layout.Root, "rl built-in", instances, versions, accounts, Prepared(versions.Selected));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SunriseInstance>> InstancesAsync(CancellationToken ct)
    {
        var local = await state.ListAsync(ct).ConfigureAwait(false);
        var play = await PlayStatsAsync(ct).ConfigureAwait(false);
        return local
            .Select(item =>
            {
                var instanceStats = play?.Instances.FirstOrDefault(entry =>
                    string.Equals(entry.InstanceId, item.Id, StringComparison.Ordinal));
                return new SunriseInstance(
                    item.Id,
                    item.Name,
                    "own",
                    item.Home,
                    null,
                    null,
                    item.Selected,
                    null,
                    null,
                    null,
                    instanceStats?.TotalSeconds ?? 0,
                    instanceStats?.LastPlayedAt?.ToUnixTimeMilliseconds())
                {
                    Kind = item.Kind,
                };
            })
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<SunriseVersions> VersionsAsync(
        bool includeAvailable,
        CancellationToken ct)
    {
        var installed = Installed();
        string? selected = null;
        var selectedPath = Path.Combine(layout.Versions, "selected");
        if (File.Exists(selectedPath))
        {
            var stored = (await File.ReadAllTextAsync(selectedPath, ct).ConfigureAwait(false)).Trim();
            // The selected tag becomes a path segment; a hand-edited or corrupt file cannot
            // redirect prepared/resource lookups outside versions. Fall back to the first build.
            if (stored.Length > 0
                && PathSafety.TryRelative(stored, out var normalized)
                && !normalized.Contains('/'))
            {
                selected = normalized;
            }
        }
        selected ??= installed.FirstOrDefault();

        if (!includeAvailable)
        {
            return new SunriseVersions(
                installed.Select(tag => new SunriseVersion(tag, null, null, true, true, false))
                    .ToArray(),
                selected);
        }

        var available = await installer.ReleasesAsync(ct).ConfigureAwait(false);
        var entries = available
            .Select(release => new SunriseVersion(
                release.Tag,
                release.Name,
                release.Published,
                installed.Contains(release.Tag, StringComparer.Ordinal),
                true,
                release.Prerelease))
            .ToArray();
        return new SunriseVersions(entries, selected);
    }

    /// <inheritdoc />
    public Task<SunriseAccounts> AccountsAsync(CancellationToken ct) =>
        Task.FromResult(new SunriseAccounts([], SignInConfigured: false, Owner: false));

    /// <inheritdoc />
    public async Task<IReadOnlyList<SunriseMod>> ModsAsync(
        string instanceId,
        CancellationToken ct)
    {
        var instance = (await state.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(item => string.Equals(item.Id, instanceId, StringComparison.Ordinal)
                || string.Equals(item.Name, instanceId, StringComparison.OrdinalIgnoreCase));
        if (instance is null)
            return [];

        return SunriseMods.Read(instance.Home)
            .Select(mod => new SunriseMod(
                mod.Name,
                mod.Version ?? string.Empty,
                mod.Source,
                mod.Id,
                mod.File,
                null,
                ContentKinds.Mod))
            .ToArray();
    }

    /// <summary>Reads the durable play ledger for this game. A broken ledger is display evidence
    /// only; it must never hide the instances or block a launch.</summary>
    private async Task<GameStats?> PlayStatsAsync(CancellationToken ct)
    {
        if (stats is null)
            return null;
        try
        {
            return await stats.GetGameAsync(SunriseIds.Ecosystem, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private bool Prepared(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return false;
        var versionDir = Path.Combine(layout.Versions, tag);
        if (!File.Exists(Path.Combine(versionDir, ".installed"))
            || !File.Exists(Path.Combine(versionDir, "research-lock.json")))
        {
            return false;
        }

        try
        {
            var (minecraft, _) = SunriseInstaller.ReadLock(versionDir);
            return File.Exists(Path.Combine(
                versionDir, ".local", "sunrise-client", minecraft, "sunrise-resources.json"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }

    private string[] Installed() =>
        Directory.Exists(layout.Versions)
            ? Directory.EnumerateDirectories(layout.Versions)
                .Where(directory => File.Exists(Path.Combine(directory, ".installed")))
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Select(name => name!)
                .OrderByDescending(name => name, StringComparer.Ordinal)
                .ToArray()
            : [];
}
