namespace Re.Eco.Hytale;

/// <summary>One requested root: a catalog project with an optional exact file id.</summary>
public sealed record HytaleModSelection(string Source, string ProjectId, string? FileId = null)
{
    /// <summary>The stable <c>source:project</c> id.</summary>
    public string Key => $"{Source}:{ProjectId}";

    /// <summary>Parses <c>source:project</c> or <c>source:project@fileId</c>. A value without a
    /// catalog prefix is read as Modifold so a person can paste a project id.</summary>
    public static bool TryParse(string? value, out HytaleModSelection selection)
    {
        selection = new HytaleModSelection(HytaleCatalogSources.Modifold, string.Empty);
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        var fileId = default(string);
        var at = trimmed.LastIndexOf('@');
        if (at >= 0)
        {
            fileId = trimmed[(at + 1)..].Trim();
            trimmed = trimmed[..at].Trim();
            if (fileId.Length == 0)
                return false;
        }

        var source = HytaleCatalogSources.Modifold;
        var project = trimmed;
        var colon = trimmed.IndexOf(':');
        if (colon >= 0)
        {
            if (!HytaleCatalogSources.TryNormalize(trimmed[..colon], out source))
                return false;
            project = trimmed[(colon + 1)..].Trim();
        }

        if (project.Length == 0 || project.Any(char.IsWhiteSpace))
            return false;
        selection = new HytaleModSelection(source, project, fileId);
        return true;
    }
}

/// <summary>One exact file the plan would install.</summary>
public sealed record HytaleResolvedMod(
    HytaleCatalogProject Project,
    HytaleCatalogFile File,
    bool Root)
{
    /// <summary>The stable <c>source:project</c> id.</summary>
    public string Key => Project.Key;
}

/// <summary>One reason a plan cannot be applied. <see cref="Kind"/> is a stable token:
/// <c>missing</c>, <c>incompatible</c>, <c>cycle</c> or <c>conflict</c>.</summary>
public sealed record HytaleResolverConflict(string PackageId, string Kind, string Message);

/// <summary>A read-only install preview: exact files in dependency-first order, blocking
/// conflicts and non-blocking observations. It never downloads or writes.</summary>
public sealed record HytaleModPlan(
    IReadOnlyList<HytaleResolvedMod> Packages,
    IReadOnlyList<HytaleResolverConflict> Conflicts,
    IReadOnlyList<string> Warnings)
{
    /// <summary>True when no conflict blocks an install.</summary>
    public bool CanApply => Conflicts.Count == 0;
}

/// <summary>Resolves requested catalog projects into an exact dependency closure. Only required
/// edges are followed; optional and embedded edges become warnings, incompatible edges become
/// conflicts, and a cycle or two different pins for one project is refused.</summary>
public sealed class HytaleModResolver(HytaleCatalogClient catalog)
{
    private readonly HytaleCatalogClient _catalog = catalog
        ?? throw new ArgumentNullException(nameof(catalog));

    /// <summary>Resolves one request against an instance version and the installed lock.</summary>
    public async Task<HytaleModPlan> ResolveAsync(
        string? instanceVersion,
        IReadOnlyList<HytaleModSelection> selections,
        IReadOnlyList<HytaleContentEntry>? installed = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selections);
        var requested = selections
            .Select(selection => $"{selection.Source}:{selection.ProjectId}")
            .ToHashSet(StringComparer.Ordinal);
        var session = new Session(this, instanceVersion, installed ?? [], requested);
        foreach (var selection in selections)
            await session.WalkAsync(selection, root: true, ct).ConfigureAwait(false);
        return new HytaleModPlan(
            session.Packages,
            session.Conflicts,
            session.Warnings);
    }

    /// <summary>Chooses the requested file, or the newest file whose declared game versions do
    /// not contradict the instance. A file without a download URL is never selected.</summary>
    internal static HytaleCatalogFile? Select(
        HytaleCatalogProject project,
        string? instanceVersion,
        string? fileId)
    {
        if (!string.IsNullOrWhiteSpace(fileId))
        {
            return project.Files.FirstOrDefault(file => string.Equals(
                    file.Id, fileId.Trim(), StringComparison.Ordinal)
                && HasDownload(file));
        }

        return project.Files
            .Where(HasDownload)
            .Where(file => HytaleGameVersion.Evaluate(instanceVersion, file.GameVersions)
                != HytaleCompatibility.Incompatible)
            .OrderByDescending(file => file.CreatedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(file => file.Version, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(file => file.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static bool HasDownload(HytaleCatalogFile file) =>
        !string.IsNullOrWhiteSpace(file.DownloadUrl);

    private sealed class Session(
        HytaleModResolver resolver,
        string? instanceVersion,
        IReadOnlyList<HytaleContentEntry> installed,
        IReadOnlySet<string> requested)
    {
        private readonly Dictionary<string, HytaleResolvedMod> _resolved =
            new(StringComparer.Ordinal);
        private readonly Dictionary<string, HytaleContentEntry> _installed = installed
            .Where(entry => entry.Enabled
                && !string.IsNullOrWhiteSpace(entry.Source)
                && !string.IsNullOrWhiteSpace(entry.ProjectId))
            .GroupBy(entry => $"{entry.Source}:{entry.ProjectId}", StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        private readonly HashSet<string> _visiting = new(StringComparer.Ordinal);
        private readonly HashSet<string> _seenConflicts = new(StringComparer.Ordinal);
        private readonly HashSet<string> _seenWarnings = new(StringComparer.Ordinal);

        public List<HytaleResolvedMod> Packages { get; } = [];
        public List<HytaleResolverConflict> Conflicts { get; } = [];
        public List<string> Warnings { get; } = [];

        public async Task WalkAsync(
            HytaleModSelection selection,
            bool root,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var key = selection.Key;
            if (_visiting.Contains(key))
            {
                Conflict(key, "cycle", $"A required dependency cycle includes '{key}'.");
                return;
            }

            if (_resolved.TryGetValue(key, out var existing))
            {
                if (!string.IsNullOrWhiteSpace(selection.FileId)
                    && !string.Equals(
                        existing.File.Id, selection.FileId, StringComparison.Ordinal))
                {
                    Conflict(
                        key,
                        "conflict",
                        $"'{key}' is pinned to both file '{existing.File.Id}' and "
                        + $"file '{selection.FileId}'.");
                }

                return;
            }

            HytaleCatalogProject project;
            try
            {
                project = await resolver._catalog.GetProjectAsync(
                    selection.Source, selection.ProjectId, ct).ConfigureAwait(false);
            }
            catch (HytaleCatalogException exception) when (exception.Status == 404)
            {
                Conflict(key, "missing", $"No catalog project '{key}'.");
                return;
            }

            var canonical = project.Key;
            if (_resolved.TryGetValue(canonical, out existing))
            {
                if (!string.IsNullOrWhiteSpace(selection.FileId)
                    && !string.Equals(
                        existing.File.Id, selection.FileId, StringComparison.Ordinal))
                {
                    Conflict(
                        canonical,
                        "conflict",
                        $"'{canonical}' is pinned to both file '{existing.File.Id}' and "
                        + $"file '{selection.FileId}'.");
                }

                return;
            }

            var file = Select(project, instanceVersion, selection.FileId);
            if (file is null)
            {
                if (!string.IsNullOrWhiteSpace(selection.FileId))
                {
                    var pinned = project.Files.FirstOrDefault(candidate => string.Equals(
                        candidate.Id, selection.FileId.Trim(), StringComparison.Ordinal));
                    Conflict(
                        canonical,
                        "missing",
                        pinned is null
                            ? $"'{canonical}' has no file '{selection.FileId}'."
                            : $"'{canonical}' file '{selection.FileId}' has no download URL.");
                }
                else
                {
                    var incompatible = project.Files.Count > 0
                        && project.Files.All(candidate => HytaleGameVersion.Evaluate(
                            instanceVersion, candidate.GameVersions)
                            == HytaleCompatibility.Incompatible);
                    Conflict(
                        canonical,
                        incompatible ? "incompatible" : "missing",
                        incompatible
                            ? $"'{canonical}' has no file for Hytale {instanceVersion}."
                            : $"'{canonical}' has no downloadable file.");
                }

                return;
            }

            if (HytaleGameVersion.Evaluate(instanceVersion, file.GameVersions)
                == HytaleCompatibility.Incompatible)
            {
                Conflict(
                    canonical,
                    "incompatible",
                    $"'{canonical}' file '{file.Id}' does not support Hytale {instanceVersion}.");
                return;
            }

            var alreadyInstalled = !root
                && _installed.TryGetValue(canonical, out var locked)
                && string.Equals(locked.FileId, file.Id, StringComparison.Ordinal);
            if (!root
                && !alreadyInstalled
                && _installed.TryGetValue(canonical, out var installedEntry)
                && !string.IsNullOrWhiteSpace(selection.FileId)
                && !string.Equals(
                    installedEntry.FileId, selection.FileId, StringComparison.Ordinal))
            {
                Conflict(
                    canonical,
                    "conflict",
                    $"'{canonical}' is installed as file '{installedEntry.FileId}' but the "
                    + $"dependency pins file '{selection.FileId}'.");
                return;
            }

            var node = new HytaleResolvedMod(project, file, root);
            _visiting.Add(key);
            if (!string.Equals(canonical, key, StringComparison.Ordinal))
                _visiting.Add(canonical);
            try
            {
                foreach (var dependency in file.Dependencies)
                {
                    var projectId = string.IsNullOrWhiteSpace(dependency.ProjectId)
                        ? dependency.Slug
                        : dependency.ProjectId;
                    var title = dependency.Title ?? projectId;
                    if (string.IsNullOrWhiteSpace(projectId))
                    {
                        Warning($"'{project.Title}' declares a dependency without an id.");
                        continue;
                    }

                    switch (dependency.Kind)
                    {
                        case HytaleDependencyKind.Optional:
                            Warning(
                                $"'{project.Title}' suggests the optional dependency '{title}'.");
                            break;
                        case HytaleDependencyKind.Embedded:
                            Warning($"'{project.Title}' embeds '{title}'.");
                            break;
                        case HytaleDependencyKind.Incompatible:
                            var incompatibleKey = $"{selection.Source}:{projectId}";
                            if (_installed.ContainsKey(incompatibleKey)
                                || requested.Contains(incompatibleKey)
                                || _resolved.ContainsKey(incompatibleKey)
                                || _visiting.Contains(incompatibleKey))
                            {
                                Conflict(
                                    incompatibleKey,
                                    "incompatible",
                                    $"'{project.Title}' is incompatible with '{title}'.");
                            }
                            else
                            {
                                Warning(
                                    $"'{project.Title}' declares incompatibility with '{title}', "
                                    + "which is not installed or selected; ignored.");
                            }
                            break;
                        default:
                            await WalkAsync(
                                new HytaleModSelection(
                                    selection.Source, projectId, dependency.VersionId),
                                root: false,
                                ct).ConfigureAwait(false);
                            break;
                    }
                }
            }
            finally
            {
                _visiting.Remove(key);
                _visiting.Remove(canonical);
            }

            _resolved[canonical] = node;
            if (!string.Equals(canonical, key, StringComparison.Ordinal))
                _resolved[key] = node;
            if (alreadyInstalled)
                Warning($"'{project.Title}' {file.Version} is already installed.");
            else
                Packages.Add(node);
        }

        private void Conflict(string packageId, string kind, string message)
        {
            if (_seenConflicts.Add($"{packageId}\n{kind}\n{message}"))
                Conflicts.Add(new HytaleResolverConflict(packageId, kind, message));
        }

        private void Warning(string message)
        {
            if (_seenWarnings.Add(message))
                Warnings.Add(message);
        }
    }
}
