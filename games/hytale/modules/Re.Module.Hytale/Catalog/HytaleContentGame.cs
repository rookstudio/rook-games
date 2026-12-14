using Re.Eco.Hytale;
using Re.Product;

namespace Re.Module.Hytale;

/// <summary>Hytale's content capability over the catalog and mods service. It lists catalog-managed
/// and local mods, searches Modifold, previews an exact dependency closure and applies that closure
/// only after the platform's explicit consent. Both the platform command and the Hytale-specific
/// command call the same mods service.</summary>
internal sealed class HytaleContentGame(
    HytaleGame game,
    HytaleModsService mods,
    HytaleCatalogClient catalog) : IContentGame, IContentApply, IContentEdit
{
    internal const string ConflictCycle = "cycle";
    internal const string ConflictConflict = "conflict";
    internal const string ConflictMissing = "missing";
    internal const string ConflictIncompatible = "incompatible";

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code the resolver emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKindMap = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictCycle, ContentSortConflictKinds.Cycle),
            new(ConflictConflict, ContentSortConflictKinds.Incompatible),
            new(ConflictMissing, ContentSortConflictKinds.Missing),
            new(ConflictIncompatible, ContentSortConflictKinds.Incompatible),
        });

    private static readonly ContentPolicy Policy = new(
        Install: ContentVersionPolicies.LatestCompatible,
        Pack: ContentVersionPolicies.Exact,
        ResolveDependencies: true,
        CheckUpdates: true);

    private static readonly ContentSource[] Sources =
    [
        new("modifold", HytaleCatalogEndpoints.ModifoldApi,
            "Modifold project search, metadata and files"),
        new("curseforge", HytaleCatalogEndpoints.CurseForgeApi,
            "CurseForge search, metadata and files (needs the user's key)"),
        new("cdn", HytaleCatalogEndpoints.ModifoldCdn, "Modifold file downloads"),
        new("cdn", HytaleCatalogEndpoints.CurseForgeCdn, "CurseForge file downloads"),
    ];

    /// <inheritdoc />
    public string GameId => HytaleGameStatus.EcosystemId;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
        CancellationToken ct = default)
    {
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var profiles = new List<ContentProfile>();
        foreach (var instance in document.Instances)
        {
            ct.ThrowIfCancellationRequested();
            profiles.Add(Profile(instance));
        }

        return profiles;
    }

    /// <summary>One instance's content profile, the same shape a list returns and an edit
    /// returns after its write.</summary>
    private ContentProfile Profile(HytaleInstance instance) => new(
        GameId,
        instance.Id,
        instance.Name,
        HytaleGameVersion.Detect(instance),
        mods.Installed(instance).Select(Entry).ToArray(),
        Policy)
    {
        Sources = Sources,
        Edit = Edits,
    };

    /// <inheritdoc />
    public ContentEditView Edits => new(Enabled: true);

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Enabling or disabling Hytale mods renames files in UserData/Mods; re-run with --yes.");
        }

        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one entry id from the content profile.");
        }

        var instance = await RequireInstanceAsync(request.InstanceId, ct).ConfigureAwait(false);
        var installed = mods.Installed(instance);
        var selected = new List<HytaleInstalledMod>(request.EntryIds.Count);
        foreach (var id in request.EntryIds)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage, "An entry id cannot be empty.");
            }

            var matches = installed
                .Where(mod => string.Equals(EntryId(mod), id.Trim(), StringComparison.Ordinal))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"No installed Hytale mod has entry id '{id}'. Run: rl hytale mods list");
            }

            if (matches.Length > 1)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"The entry id '{id}' matches more than one installed mod.");
            }

            if (!selected.Contains(matches[0]))
                selected.Add(matches[0]);
        }

        try
        {
            foreach (var mod in selected)
            {
                ct.ThrowIfCancellationRequested();
                await mods.SetEnabledAsync(instance.Id, mod.FileName, request.Enabled, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (HytaleException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        return Profile(instance);
    }

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default) =>
        throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "Hytale has no launcher-owned mod load order; files in UserData/Mods are "
            + "loaded by the client without a recorded order.");

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default) =>
        throw new ContentCapabilityException(
            ContentErrorCodes.EditUnsupported,
            "Hytale has no launcher-owned mod load order to sort.");

    private async Task<HytaleInstance> RequireInstanceAsync(
        string instanceId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Hytale content edit needs an instance id.");
        }

        try
        {
            return await game.InstanceByIdAsync(instanceId, ct).ConfigureAwait(false);
        }
        catch (HytaleInstanceNotFoundException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, $"No Hytale instance '{instanceId}'.");
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrWhiteSpace(query.InstanceId))
            return [];
        var instance = await game.InstanceByIdAsync(query.InstanceId, ct).ConfigureAwait(false);
        var version = string.IsNullOrWhiteSpace(query.GameVersion)
            ? HytaleGameVersion.Detect(instance)
            : query.GameVersion;
        var source = HytaleCatalogSources.Modifold;
        if (!string.IsNullOrWhiteSpace(query.Source)
            && !HytaleCatalogSources.TryNormalize(query.Source, out source))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                $"Unknown Hytale catalog source '{query.Source}'. Use modifold or curseforge.");
        }
        if (source == HytaleCatalogSources.CurseForge && !catalog.HasCurseForgeKey)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "CurseForge needs the user's key. Set RL_HYTALE_CURSEFORGE_KEY and retry.");
        }

        var page = await catalog.SearchAsync(
            new HytaleCatalogQuery(
                source,
                query.Query ?? string.Empty,
                Page: Math.Max(1, query.Page),
                Limit: Math.Clamp(query.Limit, 1, 100),
                GameVersion: version),
            ct).ConfigureAwait(false);
        var projects = page.Projects;
        if (!string.IsNullOrWhiteSpace(version))
        {
            projects = projects
                .Where(project => HytaleGameVersion.Evaluate(version, project.GameVersions)
                    != HytaleCompatibility.Incompatible)
                .ToArray();
        }
        return projects.Select(project => Package(project, page.Page)).ToArray();
    }

    /// <inheritdoc />
    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Hytale plan needs an instance id.");
        }

        var selections = Selections(request.Selections);

        HytaleModPlan plan;
        try
        {
            plan = await mods.PlanAsync(request.InstanceId, selections, ct)
                .ConfigureAwait(false);
        }
        catch (HytaleInstanceNotFoundException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, exception.Message);
        }
        catch (HytaleException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var packages = plan.Packages
            .Select(resolved => Package(resolved.Project, resolved.File))
            .ToArray();
        return new ContentResolution(
            plan.CanApply,
            packages,
            plan.Packages.Count == 0
                ? "rl hytale mods search"
                : "rl hytale mods install --select <selection> --allow-download --yes")
        {
            Conflicts = plan.Conflicts
                .Select(conflict => ConflictKindMap.Conflict(
                    conflict.PackageId, conflict.Kind, conflict.Message))
                .ToArray(),
            Warnings = plan.Warnings,
        };
    }

    /// <inheritdoc />
    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.InstanceId))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, "A Hytale apply needs an instance id.");
        }

        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Installing Hytale mods needs --yes.");
        }

        if (!request.AllowDownload)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.DownloadNotAllowed,
                "Installing Hytale mods downloads files; re-run with --allow-download.");
        }

        var selections = Selections(request.Selections);
        progress?.Report(new ContentApplyProgress(ContentApplyStages.Resolve));
        HytaleModsResult result;
        try
        {
            result = await mods.InstallAsync(
                request.InstanceId,
                selections,
                request.AllowDownload,
                progress is null ? null : new ModProgress(progress),
                ct).ConfigureAwait(false);
        }
        catch (HytaleInstanceNotFoundException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.NoInstance, exception.Message);
        }
        catch (HytaleException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var packages = result.Packages
            .Select(resolved => Package(resolved.Project, resolved.File))
            .ToArray();
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Complete, packages.Length, packages.Length, 1));
        return new ContentApplyResult(
            Applied: true,
            packages,
            result.Warnings,
            "rl hytale mods list")
        {
            NextCommand = new LauncherNextCommand("hytale mods list", []),
        };
    }

    private static IReadOnlyList<HytaleModSelection> Selections(
        IReadOnlyList<ContentSelection> selections)
    {
        if (selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one source:project selection.");
        }

        var parsed = new List<HytaleModSelection>(selections.Count);
        foreach (var selection in selections)
        {
            if (!HytaleModSelection.TryParse(selection.PackageId, out var item))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{selection.PackageId}' is not a source:project selection.");
            }

            parsed.Add(item with { FileId = selection.Version ?? item.FileId });
        }

        return parsed;
    }

    /// <summary>The stable id a content profile lists for one installed mod: the catalog
    /// <c>source:project</c>, or the file name for a local entry.</summary>
    internal static string EntryId(HytaleInstalledMod mod) =>
        string.IsNullOrWhiteSpace(mod.Source) || string.IsNullOrWhiteSpace(mod.ProjectId)
            ? mod.FileName
            : $"{mod.Source}:{mod.ProjectId}";

    private static ContentEntry Entry(HytaleInstalledMod mod)
    {
        var id = EntryId(mod);
        var facts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(mod.Source))
            facts["provider"] = mod.Source;
        if (!string.IsNullOrWhiteSpace(mod.ProjectId))
            facts["projectId"] = mod.ProjectId;
        if (!string.IsNullOrWhiteSpace(mod.FileId))
            facts["fileId"] = mod.FileId;
        if (mod.SizeBytes is { } size)
            facts["size"] = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(mod.Sha256))
            facts["sha256"] = mod.Sha256;
        if (!string.IsNullOrWhiteSpace(mod.Author))
            facts["author"] = mod.Author;
        if (!string.IsNullOrWhiteSpace(mod.ReleaseType))
            facts["releaseType"] = mod.ReleaseType;
        return new ContentEntry(
            id,
            mod.Name,
            ContentKinds.Mod,
            mod.Version,
            string.IsNullOrWhiteSpace(mod.Source) ? null : mod.Source,
            mod.Enabled,
            Pinned: mod.Managed)
        {
            Dependencies = mod.Dependencies,
            Facts = facts,
        };
    }

    private static ContentPackage Package(HytaleCatalogProject project, int page)
    {
        var file = project.Files
            .OrderByDescending(candidate => candidate.CreatedAt ?? DateTimeOffset.MinValue)
            .FirstOrDefault();
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provider"] = project.Source,
            ["projectId"] = project.Id,
            ["page"] = page.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (file is not null)
        {
            facts["fileId"] = file.Id;
            facts["size"] = file.SizeBytes.ToString(
                System.Globalization.CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(file.Sha256))
                facts["sha256"] = file.Sha256;
            if (!string.IsNullOrWhiteSpace(file.ReleaseChannel))
                facts["releaseType"] = file.ReleaseChannel;
        }
        if (!string.IsNullOrWhiteSpace(project.Owner))
            facts["author"] = project.Owner;

        return new ContentPackage(
            project.Key,
            project.Title,
            ContentKinds.Mod,
            file?.Version,
            project.Source,
            project.Summary)
        {
            Dependencies = Dependencies(project),
            Facts = facts,
        };
    }

    private static ContentPackage Package(
        HytaleCatalogProject project,
        HytaleCatalogFile file)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["provider"] = project.Source,
            ["projectId"] = project.Id,
            ["fileId"] = file.Id,
            ["size"] = file.SizeBytes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrWhiteSpace(file.Sha256))
            facts["sha256"] = file.Sha256;
        if (!string.IsNullOrWhiteSpace(file.ReleaseChannel))
            facts["releaseType"] = file.ReleaseChannel;
        if (!string.IsNullOrWhiteSpace(project.Owner))
            facts["author"] = project.Owner;
        return new ContentPackage(
            project.Key,
            project.Title,
            ContentKinds.Mod,
            file.Version,
            project.Source,
            project.Summary)
        {
            Dependencies = file.Dependencies
                .Where(dependency => dependency.Kind != HytaleDependencyKind.Incompatible)
                .Select(dependency => new ContentPackageDependency(
                    $"{project.Source}:{dependency.ProjectId}",
                    dependency.VersionNumber,
                    dependency.Kind == HytaleDependencyKind.Required)
                {
                    Kind = Token(dependency.Kind),
                    VersionRange = dependency.VersionNumber,
                })
                .ToArray(),
            Facts = facts,
        };
    }

    private static IReadOnlyList<ContentPackageDependency> Dependencies(
        HytaleCatalogProject project) =>
        project.Files
            .SelectMany(file => file.Dependencies)
            .Where(dependency => dependency.Kind != HytaleDependencyKind.Incompatible)
            .GroupBy(dependency => dependency.ProjectId, StringComparer.Ordinal)
            .Select(group => group.First())
            .Select(dependency => new ContentPackageDependency(
                $"{project.Source}:{dependency.ProjectId}",
                dependency.VersionNumber,
                Required: dependency.Kind == HytaleDependencyKind.Required)
            {
                Kind = Token(dependency.Kind),
                VersionRange = dependency.VersionNumber,
            })
            .ToArray();

    private static string Token(HytaleDependencyKind kind) => kind switch
    {
        HytaleDependencyKind.Required => "required",
        HytaleDependencyKind.Optional => "optional",
        HytaleDependencyKind.Incompatible => "incompatible",
        HytaleDependencyKind.Embedded => "embedded",
        _ => "unknown",
    };

    private sealed class ModProgress(IProgress<ContentApplyProgress> sink)
        : IProgress<HytaleModProgress>
    {
        public void Report(HytaleModProgress value)
        {
            var fraction = value.TotalBytes > 0
                ? Math.Clamp((double)value.CompletedBytes / value.TotalBytes, 0, 1)
                : value.Total > 0
                    ? Math.Clamp((double)value.Completed / value.Total, 0, 1)
                    : 0;
            sink.Report(new ContentApplyProgress(
                value.Stage, value.Completed, value.Total, fraction));
        }
    }
}
