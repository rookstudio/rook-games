namespace Re.Eco.Valheim;

/// <summary>Installs Thunderstore packages into the active profile, resolves exact dependency
/// closures, bootstraps the BepInEx loader on demand, and records file ownership per package.
/// The loader is a singleton: a package that pins an old pack never downgrades an installed one.</summary>
public sealed class ValheimMods(
    ValheimLayout layout,
    IThunderstoreClient client,
    BepInExLoader loader,
    ValheimProfiles profiles,
    Func<bool>? isGameRunning = null)
{
    private static readonly string[] DocumentationNames =
    [
        "readme", "readme.md", "readme.txt",
        "changelog", "changelog.md", "changelog.txt",
        "manifest.json", "icon.png", "icon.jpg", "icon.jpeg",
        "license", "license.md", "license.txt",
    ];

    private readonly Func<bool> _isGameRunning = isGameRunning ?? ValheimProcess.IsRunning;

    /// <summary>Reads one Thunderstore search page.</summary>
    public Task<ThunderstoreSearchPage> SearchAsync(
        string query,
        int limit,
        CancellationToken ct) =>
        client.SearchAsync(query, limit, ct);

    /// <summary>The packages recorded in the active profile.</summary>
    public IReadOnlyList<ValheimInstalledPackage> List(bool all)
    {
        var name = profiles.EnsureDefaultActive();
        var document = profiles.Read(name);
        return document.Packages
            .Where(package => all || package.Enabled)
            .OrderBy(package => package.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Installs packages, their exact dependencies and the loader when it is missing.</summary>
    public async Task<ValheimModInstallResult> InstallAsync(
        IReadOnlyList<string> tokens,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        if (tokens.Count == 0)
            throw new ArgumentException("Name at least one package.", nameof(tokens));
        if (_isGameRunning())
        {
            throw new InvalidOperationException(
                "Valheim is running. Close the game before installing mods.");
        }

        profiles.EnsureDefaultActive();
        var resolved = await ResolveAsync(tokens, ct).ConfigureAwait(false);
        var loaderResult = await EnsureLoaderAsync(resolved, ct).ConfigureAwait(false);
        profiles.EnsureActiveLinks();

        var profileName = profiles.EnsureDefaultActive();
        var document = profiles.Read(profileName);
        var warnings = new List<string>(resolved.Warnings);
        var existing = document.Packages.ToDictionary(
            package => package.Key, StringComparer.OrdinalIgnoreCase);
        var prepared = new List<PreparedPackage>();
        var installed = new List<string>();
        foreach (var version in resolved.Packages)
        {
            if (ValheimSteam.IsLoaderPackage(version.Namespace, version.Name))
                continue;
            if (existing.TryGetValue(version.Key, out var current)
                && string.Equals(current.Version, version.Version, StringComparison.Ordinal)
                && FilesIntact(current))
            {
                existing[version.Key] = current with { Enabled = true };
                installed.Add(version.Key);
                continue;
            }
            var zip = await client.DownloadAsync(version, ct).ConfigureAwait(false);
            var entries = SafeZip.Read(zip);
            var files = MapPackage(entries, version.Namespace, version.Name, warnings);
            if (files.Count == 0)
            {
                warnings.Add($"{version.Key} contained no installable files.");
                continue;
            }
            prepared.Add(new PreparedPackage(version, files));
        }

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var package in document.Packages)
        {
            if (resolved.Packages.Any(version => string.Equals(
                    version.Key, package.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            foreach (var file in package.Files)
                owners[file.Path] = package.Key;
        }
        foreach (var package in prepared)
        {
            foreach (var file in package.Files)
            {
                if (owners.TryGetValue(file.Path, out var owner)
                    && !string.Equals(owner, package.Version.Key, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"{package.Version.Key} and {owner} both write '{file.Path}' into the "
                        + "active profile. Remove one of them before installing.");
                }
                owners[file.Path] = package.Version.Key;
            }
        }

        var root = layout.ProfileRoot(profileName);
        var writes = new List<ValheimFileWrite>();
        var deletes = new List<string>();
        foreach (var package in prepared)
        {
            if (existing.TryGetValue(package.Version.Key, out var previous))
            {
                foreach (var file in previous.Files)
                {
                    if (package.Files.Any(candidate => string.Equals(
                            candidate.Path, file.Path, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                    var path = ValheimFiles.CombineChecked(root, file.Path);
                    if (File.Exists(path)
                        && string.Equals(
                            ValheimFiles.Sha256(path), file.Sha256, StringComparison.Ordinal))
                    {
                        deletes.Add(ProfileTarget(profileName, file.Path));
                    }
                }
            }
            var owned = new List<ValheimManagedFile>();
            foreach (var file in package.Files)
            {
                writes.Add(new ValheimFileWrite(
                    ProfileTarget(profileName, file.Path),
                    file.Content));
                owned.Add(new ValheimManagedFile(file.Path, ValheimFiles.Sha256(file.Content)));
            }
            var entry = new ValheimInstalledPackage(
                package.Version.Namespace,
                package.Version.Name,
                package.Version.Version,
                package.Version.Dependencies,
                true,
                owned);
            existing[entry.Key] = entry;
            installed.Add(entry.Key);
        }

        var updated = document with { Packages = existing.Values.ToArray() };
        writes.Add(new ValheimFileWrite(
            ProfileTarget(profileName, "profile.json"),
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                updated, ValheimFiles.JsonOptions)));
        await profiles.ApplyAsync(
            new ValheimProfileChange(profileName, writes, deletes),
            ct).ConfigureAwait(false);
        DeleteEmptyDirectories(root);
        return new ValheimModInstallResult(
            resolved.Requested,
            resolved.Dependencies,
            installed,
            loaderResult,
            loaderResult is null,
            warnings);
    }

    /// <summary>Enables or disables packages in the active profile.</summary>
    public ValheimToggleResult SetEnabled(
        IReadOnlyList<string> tokens,
        bool enabled,
        bool force) =>
        profiles.SetEnabled(tokens, enabled, force);

    /// <summary>Removes packages and their owned unchanged files.</summary>
    public ValheimRemoveResult Remove(IReadOnlyList<string> tokens, bool force) =>
        profiles.Remove(tokens, force);

    /// <summary>Compares installed packages with Thunderstore's latest versions.</summary>
    public async Task<ValheimOutdatedResult> OutdatedAsync(
        IReadOnlyList<string> tokens,
        CancellationToken ct)
    {
        var profileName = profiles.EnsureDefaultActive();
        var document = profiles.Read(profileName);
        var targets = Select(document, tokens);
        var outdated = new List<ValheimOutdatedPackage>();
        foreach (var package in targets)
        {
            var latest = await client.GetLatestAsync(package.Namespace, package.Name, ct)
                .ConfigureAwait(false);
            if (!string.Equals(latest.Version, package.Version, StringComparison.Ordinal))
            {
                outdated.Add(new ValheimOutdatedPackage(
                    package.Namespace, package.Name, package.Version, latest.Version));
            }
        }
        return new ValheimOutdatedResult(outdated);
    }

    /// <summary>Installs the newest version of every selected outdated package.</summary>
    public async Task<ValheimUpdateResult> UpdateAsync(
        IReadOnlyList<string> tokens,
        CancellationToken ct)
    {
        var outdated = await OutdatedAsync(tokens, ct).ConfigureAwait(false);
        if (outdated.Packages.Count == 0)
            return new ValheimUpdateResult([], [], []);
        var specs = outdated.Packages
            .Select(package => $"{package.Namespace}/{package.Name}@{package.LatestVersion}")
            .ToArray();
        var install = await InstallAsync(specs, ct).ConfigureAwait(false);
        return new ValheimUpdateResult(
            outdated.Packages,
            install.Installed,
            install.Warnings);
    }

    private static IReadOnlyList<ValheimInstalledPackage> Select(
        ValheimProfileDocument document,
        IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0 || tokens.Any(token => string.Equals(
                token, "all", StringComparison.OrdinalIgnoreCase)))
        {
            return document.Packages;
        }
        return tokens
            .Select(token => ValheimPackageMatcher.Match(document, token))
            .DistinctBy(package => package.Key)
            .ToArray();
    }

    private async Task<ValheimLoaderResult?> EnsureLoaderAsync(
        Resolution resolved,
        CancellationToken ct)
    {
        var state = loader.Inspect();
        var requested = resolved.Packages
            .FirstOrDefault(version => ValheimSteam.IsLoaderPackage(
                version.Namespace, version.Name));
        var pinned = resolved.LoaderRequirements.FirstOrDefault();
        if (state.Installed)
        {
            if (requested is not null && !string.Equals(
                    requested.Version, state.Version, StringComparison.Ordinal))
            {
                resolved.Warnings.Add(
                    $"The loader {state.Version ?? "already installed"} is kept; the requested "
                    + $"{requested.Version} was not installed automatically. Run: rl valheim "
                    + "loader install --allow-network --allow-write to update it.");
            }
            else if (pinned is not null)
            {
                resolved.Warnings.Add(
                    $"The loader is already installed ({state.Version ?? "unknown"}); the package "
                    + $"pinned {pinned.Version}, which is treated as a minimum. Use "
                    + "'rl valheim loader install' to update it.");
            }
            return null;
        }

        var latest = await client.GetLatestAsync(
            ValheimSteam.LoaderNamespace, ValheimSteam.LoaderName, ct).ConfigureAwait(false);
        if (requested is not null
            && !string.Equals(requested.Version, latest.Version, StringComparison.Ordinal))
        {
            resolved.Warnings.Add(
                $"The requested loader {requested.Version} is not installed directly; the latest "
                + $"{latest.Version} is used so a pinned dependency cannot downgrade it.");
        }
        var zip = await client.DownloadAsync(latest, ct).ConfigureAwait(false);
        var result = await loader.InstallAsync(zip, latest.Version, force: false, ct)
            .ConfigureAwait(false);
        if (pinned is not null
            && !string.Equals(pinned.Version, latest.Version, StringComparison.Ordinal))
        {
            resolved.Warnings.Add(
                $"The package pinned loader {pinned.Version}; the latest {latest.Version} was "
                + "installed instead.");
        }
        return result;
    }

    private async Task<Resolution> ResolveAsync(
        IReadOnlyList<string> tokens,
        CancellationToken ct)
    {
        var requested = new List<ValheimPackageRef>();
        var dependencies = new List<ValheimPackageRef>();
        var versions = new Dictionary<string, ThunderstorePackageVersion>(
            StringComparer.OrdinalIgnoreCase);
        var loaderRequirements = new List<ThunderstorePackageSpec>();
        var warnings = new List<string>();
        var pending = new Queue<(ThunderstorePackageSpec Spec, bool Root)>();

        foreach (var token in tokens)
        {
            var spec = ThunderstorePackageSpec.TryParse(token, out var parsed)
                ? parsed
                : await ResolveDisplayNameAsync(token, ct).ConfigureAwait(false);
            pending.Enqueue((spec, true));
        }

        var guard = 0;
        while (pending.Count > 0)
        {
            if (++guard > 500)
                throw new InvalidOperationException("The dependency graph is too large.");
            var (spec, root) = pending.Dequeue();
            if (ValheimSteam.IsLoaderPackage(spec.Namespace, spec.Name))
            {
                if (!versions.ContainsKey(spec.Key))
                {
                    var version = await ResolveVersionAsync(spec, ct).ConfigureAwait(false);
                    versions[version.Key] = version;
                    requested.Add(new ValheimPackageRef(
                        version.Namespace, version.Name, version.Version));
                }
                continue;
            }
            if (versions.TryGetValue(spec.Key, out var known)
                && spec.Version is { } wanted
                && !string.Equals(known.Version, wanted, StringComparison.Ordinal))
            {
                warnings.Add(
                    $"{spec.Key} is pinned at both {known.Version} and {wanted}; keeping "
                    + $"{known.Version}. Remove one of the mods or install a compatible version.");
            }
            if (!versions.TryGetValue(spec.Key, out var resolvedVersion))
            {
                resolvedVersion = await ResolveVersionAsync(spec, ct).ConfigureAwait(false);
                versions[resolvedVersion.Key] = resolvedVersion;
                var reference = new ValheimPackageRef(
                    resolvedVersion.Namespace, resolvedVersion.Name, resolvedVersion.Version);
                if (root)
                    requested.Add(reference);
                else
                    dependencies.Add(reference);
            }
            else if (root && requested.All(candidate => !string.Equals(
                         candidate.Key, spec.Key, StringComparison.OrdinalIgnoreCase)))
            {
                requested.Add(new ValheimPackageRef(
                    resolvedVersion.Namespace, resolvedVersion.Name, resolvedVersion.Version));
            }

            foreach (var dependencyText in resolvedVersion.Dependencies)
            {
                if (!ThunderstorePackageSpec.TryParse(dependencyText, out var dependency))
                {
                    warnings.Add(
                        $"{resolvedVersion.Key} has a dependency this launcher cannot parse: "
                        + dependencyText);
                    continue;
                }
                if (ValheimSteam.IsLoaderPackage(dependency.Namespace, dependency.Name))
                {
                    loaderRequirements.Add(dependency);
                    continue;
                }
                if (versions.ContainsKey(dependency.Key))
                    continue;
                if (dependency.Version is null)
                {
                    warnings.Add(
                        $"{resolvedVersion.Key} names dependency {dependencyText} without a version.");
                    continue;
                }
                pending.Enqueue((dependency, false));
            }
        }

        return new Resolution(
            requested,
            dependencies,
            versions.Values.ToArray(),
            loaderRequirements,
            warnings);
    }

    private async Task<ThunderstorePackageSpec> ResolveDisplayNameAsync(
        string token,
        CancellationToken ct)
    {
        var page = await client.SearchAsync(token, 10, ct).ConfigureAwait(false);
        var exact = page.Packages
            .Where(package => string.Equals(
                package.Name, token, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (exact.Length == 1)
            return new ThunderstorePackageSpec(
                exact[0].Namespace, exact[0].Name, null, token);
        if (exact.Length > 1 || page.Packages.Count > 1)
        {
            var candidates = (exact.Length > 1 ? exact : page.Packages.ToArray())
                .Select(package => package.FullName)
                .ToArray();
            throw new InvalidOperationException(
                $"'{token}' is ambiguous on Thunderstore. Use one of: "
                + string.Join(", ", candidates));
        }
        if (page.Packages.Count == 1)
        {
            return new ThunderstorePackageSpec(
                page.Packages[0].Namespace, page.Packages[0].Name, null, token);
        }
        throw new ThunderstoreNotFoundException(
            $"Thunderstore has no Valheim package matching '{token}'.");
    }

    private async Task<ThunderstorePackageVersion> ResolveVersionAsync(
        ThunderstorePackageSpec spec,
        CancellationToken ct) =>
        spec.Version is { } version
            ? await client.GetVersionAsync(spec.Namespace, spec.Name, version, ct)
                .ConfigureAwait(false)
            : await client.GetLatestAsync(spec.Namespace, spec.Name, ct).ConfigureAwait(false);

    private static List<ZipFile> MapPackage(
        IReadOnlyList<SafeZipEntry> entries,
        string @namespace,
        string name,
        List<string> warnings)
    {
        var packageDirectory = $"{@namespace}-{name}";
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
                continue;
            var mapped = MapEntry(entry.Path, packageDirectory);
            if (mapped is null)
            {
                if (!IsDocumentation(entry.Path))
                    warnings.Add($"Skipped {entry.Path} from {@namespace}/{name}.");
                continue;
            }
            files[mapped] = entry.Content;
        }
        return files
            .Select(pair => new ZipFile(pair.Key, pair.Value))
            .OrderBy(file => file.Path, StringComparer.Ordinal)
            .ToList();
    }

    private static string? MapEntry(string path, string packageDirectory)
    {
        if (path.StartsWith("BepInEx/core/", StringComparison.Ordinal)
            || path.StartsWith("core/", StringComparison.Ordinal))
        {
            return null;
        }
        if (path.StartsWith("BepInEx/plugins/", StringComparison.Ordinal))
        {
            return Plugin(path["BepInEx/plugins/".Length..], packageDirectory);
        }
        if (path.StartsWith("plugins/", StringComparison.Ordinal))
            return Plugin(path["plugins/".Length..], packageDirectory);
        foreach (var content in new[] { "patchers", "monomod", "config" })
        {
            var prefixed = $"BepInEx/{content}/";
            if (path.StartsWith(prefixed, StringComparison.Ordinal))
                return $"BepInEx/{content}/" + path[prefixed.Length..];
            var bare = $"{content}/";
            if (path.StartsWith(bare, StringComparison.Ordinal))
                return $"BepInEx/{content}/" + path[bare.Length..];
        }
        if (path.Contains('/', StringComparison.Ordinal))
            return null;
        if (IsDocumentation(path))
            return null;
        return path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? $"BepInEx/plugins/{packageDirectory}/{path}"
            : null;
    }

    private static string? Plugin(string rest, string packageDirectory) =>
        string.IsNullOrWhiteSpace(rest)
            ? null
            : $"BepInEx/plugins/{packageDirectory}/{rest}";

    private static bool IsDocumentation(string path)
    {
        var file = path.Replace('\\', '/');
        var slash = file.LastIndexOf('/');
        if (slash >= 0)
            file = file[(slash + 1)..];
        return DocumentationNames.Any(name => string.Equals(
            file, name, StringComparison.OrdinalIgnoreCase));
    }

    private static string ProfileTarget(string profile, string relative) =>
        $"profiles/{profile}/{relative}";

    private bool FilesIntact(ValheimInstalledPackage package)
    {
        var root = layout.ProfileRoot(profiles.EnsureDefaultActive());
        return package.Files.All(file =>
        {
            var path = ValheimFiles.CombineChecked(root, file.Path);
            return File.Exists(path)
                && string.Equals(
                    ValheimFiles.Sha256(path), file.Sha256, StringComparison.Ordinal);
        });
    }

    private static void DeleteEmptyDirectories(string root)
    {
        if (!Directory.Exists(root))
            return;
        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(path => path.Length))
        {
            if (Directory.Exists(directory)
                && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
    }

    private sealed record ZipFile(string Path, byte[] Content);

    private sealed record PreparedPackage(
        ThunderstorePackageVersion Version,
        IReadOnlyList<ZipFile> Files);

    private sealed record Resolution(
        IReadOnlyList<ValheimPackageRef> Requested,
        IReadOnlyList<ValheimPackageRef> Dependencies,
        IReadOnlyList<ThunderstorePackageVersion> Packages,
        IReadOnlyList<ThunderstorePackageSpec> LoaderRequirements,
        List<string> Warnings);
}
