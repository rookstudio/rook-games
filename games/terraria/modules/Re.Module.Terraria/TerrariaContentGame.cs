using System.Globalization;
using Re.Eco.Terraria;
using Re.Product;

namespace Re.Module.Terraria;

/// <summary>Terraria's content capability over the existing tModLoader catalog and mods service.
/// There is one install, so the profile id is <see cref="ContentInstanceIds.Single"/>; listing
/// reads the local Workshop and save roots, search reads the public catalog, resolution previews
/// the exact internal-name closure, and apply reuses <see cref="TerrariaMods.InstallAsync"/> and
/// therefore the same Steam download, settle check and kernel-backed enabled.json write every
/// other mod surface uses.</summary>
internal sealed class TerrariaContentGame(
    TerrariaGame game,
    TerrariaMods mods,
    TerrariaModCatalog catalog) : IContentGame, IContentApply, IContentEdit
{
    private static readonly ContentPolicy Policy = new(
        Install: ContentVersionPolicies.LatestCompatible,
        Pack: ContentVersionPolicies.Exact,
        ResolveDependencies: true,
        CheckUpdates: true);

    private static readonly ContentSource[] Sources =
    [
        new("catalog", "https://tmlapis.le0n.dev/1.4",
            "Public tModLoader catalog metadata, versions and dependency references"),
        new("workshop", "steam://workshop/1281930",
            "Steam Workshop content downloaded by the Steam client"),
    ];

    internal const string ConflictIncompatible = "incompatible";
    internal const string ConflictVersion = "version";
    internal const string ConflictUnverifiable = "unverifiable";

    /// <summary>The explicit map from this adapter's conflict codes to the platform's stable
    /// neutral kinds. Every code this adapter emits is listed; conformance requires the map.</summary>
    internal static readonly ContentConflictKindMap ConflictKindMap = new(
        new KeyValuePair<string, string>[]
        {
            new(ConflictIncompatible, ContentSortConflictKinds.Incompatible),
            new(ConflictVersion, ContentSortConflictKinds.Incompatible),
            new(ConflictUnverifiable, ContentSortConflictKinds.Other),
        });

    /// <inheritdoc />
    public string GameId => TerrariaGameStatus.EcosystemId;

    /// <inheritdoc />
    public ContentEditView Edits => new(Enabled: true);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentProfile>> ListProfilesAsync(
        CancellationToken ct = default)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (!status.TModLoader.Installed)
            return [];
        return
        [
            new ContentProfile(
                GameId,
                ContentInstanceIds.Single,
                "tModLoader",
                game.InstalledTModLoaderVersion,
                status.Mods.Select(Entry).ToArray(),
                Policy)
            {
                Sources = Sources,
            },
        ];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ContentPackage>> SearchAsync(
        ContentQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        EnsureInstance(query.InstanceId);
        if (!string.IsNullOrWhiteSpace(query.Kind)
            && !string.Equals(query.Kind, ContentKinds.Mod, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        EnsureSource(query.Source);
        var limit = Math.Clamp(query.Limit, 1, 100);
        var page = Math.Max(1, query.Page);
        var take = (int)Math.Min(100L, (long)page * limit);
        var result = await catalog.SearchCompatibleAsync(
                query.Query,
                take,
                game.InstalledTModLoaderVersion,
                ct)
            .ConfigureAwait(false);
        var offset = (int)Math.Min(int.MaxValue, (long)(page - 1) * limit);
        return result.Mods
            .Skip(offset)
            .Take(limit)
            .Select(Package)
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<ContentResolution> ResolveAsync(
        ContentPlanRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureInstance(request.InstanceId);
        if (request.Selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one workshop:<id> or tmodloader:<name> selection.");
        }

        var installedVersion = game.InstalledTModLoaderVersion;
        var local = await mods.ListAsync(ct).ConfigureAwait(false);
        var packages = new Dictionary<string, ContentPackage>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var conflicts = new List<ContentConflict>();

        void Add(TerrariaModInfo mod)
        {
            var id = $"workshop:{mod.WorkshopId.ToString(CultureInfo.InvariantCulture)}";
            if (packages.ContainsKey(id))
                return;
            if (!TerrariaModCatalog.IsCompatible(mod, installedVersion))
            {
                conflicts.Add(ConflictKindMap.Conflict(
                    id,
                    ConflictIncompatible,
                    $"{mod.DisplayName} targets tModLoader "
                    + $"{string.Join(", ", mod.Versions.Select(version => version.TModLoaderVersion).Distinct())}, "
                    + $"not {installedVersion}."));
            }
            packages[id] = Package(mod);
        }

        foreach (var selection in request.Selections)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryParse(selection.PackageId, out var workshopId, out var internalName))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{selection.PackageId}' is not a workshop:<id> or tmodloader:<name> selection.");
            }

            if (workshopId is { } id)
            {
                var info = await catalog
                    .FindAsync(id.ToString(CultureInfo.InvariantCulture), ct)
                    .ConfigureAwait(false);
                if (info is not null)
                {
                    CheckPin(selection, info.Version, conflicts);
                    var (workshopClosure, closureWarnings) = await catalog
                        .ResolveClosureAsync(info.InternalName, ct)
                        .ConfigureAwait(false);
                    warnings.AddRange(closureWarnings);
                    foreach (var mod in workshopClosure)
                        Add(mod);
                    continue;
                }

                var installed = local.FirstOrDefault(mod => mod.WorkshopId == id);
                if (installed is not null)
                {
                    CheckPin(selection, installed.Version, conflicts);
                    packages[$"workshop:{id.ToString(CultureInfo.InvariantCulture)}"] =
                        Package(installed);
                    continue;
                }

                var unknownId = $"workshop:{id.ToString(CultureInfo.InvariantCulture)}";
                CheckPin(selection, currentVersion: null, conflicts);
                packages[unknownId] = new ContentPackage(
                    unknownId,
                    $"Workshop item {id.ToString(CultureInfo.InvariantCulture)}",
                    ContentKinds.Mod,
                    Source: "workshop")
                {
                    Facts = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["workshopId"] = id.ToString(CultureInfo.InvariantCulture),
                    },
                };
                warnings.Add(
                    $"The public catalog has no metadata for Workshop item "
                    + $"{id.ToString(CultureInfo.InvariantCulture)}; Steam will provide its file "
                    + "and name after the download.");
                continue;
            }

            var (closure, nameWarnings) = await catalog
                .ResolveClosureAsync(internalName!, ct)
                .ConfigureAwait(false);
            warnings.AddRange(nameWarnings);
            if (closure.Count == 0)
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable,
                    $"No tModLoader catalog item matched '{internalName}'.");
            }
            CheckPin(selection, closure[0].Version, conflicts);
            foreach (var mod in closure)
                Add(mod);
        }

        return new ContentResolution(
            conflicts.Count == 0,
            packages.Values.ToArray(),
            packages.Count == 0 ? null : "rl terraria mods list")
        {
            Conflicts = conflicts,
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToArray(),
        };
    }

    /// <inheritdoc />
    public async Task<ContentApplyResult> ApplyAsync(
        ContentApplyRequest request,
        IProgress<ContentApplyProgress>? progress,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Installing tModLoader mods writes enabled.json; re-run with confirmation.");
        }
        if (!request.AllowDownload)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.DownloadNotAllowed,
                "Installing tModLoader mods downloads Workshop content; re-run with download "
                + "consent.");
        }
        if (request.Selections.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one workshop:<id> or tmodloader:<name> selection.");
        }

        progress?.Report(new ContentApplyProgress(ContentApplyStages.Resolve));
        var resolution = await ResolveAsync(
                new ContentPlanRequest(request.InstanceId, request.Selections, request.Policy),
                ct)
            .ConfigureAwait(false);
        if (!resolution.CanApply)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable,
                "The tModLoader plan has conflicts: "
                + string.Join("; ", resolution.Conflicts.Select(conflict => conflict.Message)));
        }

        var specs = request.Selections.Select(Spec).ToArray();
        TerrariaModInstallResult result;
        try
        {
            result = await mods.InstallAsync(
                    specs,
                    force: false,
                    progress: new StageProgress(progress),
                    ct)
                .ConfigureAwait(false);
        }
        catch (ArgumentException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidOperationException or TimeoutException)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var packages = result.Requested
            .Concat(result.Dependencies)
            .DistinctBy(mod => mod.WorkshopId)
            .Select(Package)
            .ToArray();
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Verify, packages.Length, packages.Length));
        progress?.Report(new ContentApplyProgress(
            ContentApplyStages.Complete, packages.Length, packages.Length, 1));
        var next = new LauncherNextCommand("terraria mods list", []);
        return new ContentApplyResult(
            true,
            packages,
            resolution.Warnings
                .Concat(result.Warnings)
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            next.ToCommandLine())
        {
            NextCommand = next,
        };
    }

    /// <inheritdoc />
    public async Task<ContentProfile> SetEnabledAsync(
        ContentToggleRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureInstance(request.InstanceId);
        if (!request.Confirmed)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.ConsentRequired,
                "Changing enabled tModLoader mods writes enabled.json; re-run with --yes.");
        }

        if (request.EntryIds.Count == 0)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                "Add at least one entry id from the profile.");
        }

        var before = await SingleProfileAsync(ct).ConfigureAwait(false);
        var byId = before.Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var names = new List<string>(request.EntryIds.Count);
        foreach (var id in request.EntryIds)
        {
            if (!byId.TryGetValue(id, out var entry))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.InvalidPackage,
                    $"'{id}' is not an installed tModLoader entry id; run 'rl content show "
                    + $"--instance {ContentInstanceIds.Single}' for the ids this install lists.");
            }

            if (!entry.Facts.TryGetValue("internalName", out var name)
                || string.IsNullOrWhiteSpace(name))
            {
                throw new ContentCapabilityException(
                    ContentErrorCodes.Unresolvable,
                    $"The installed entry '{id}' has no internal mod name to toggle.");
            }

            names.Add(name);
        }

        // One read and one write of enabled.json: the same file and the same running-game refusal
        // the mod command uses, with no per-entry rewrite in between.
        try
        {
            var enabled = await mods.ReadEnabledAsync(ct).ConfigureAwait(false);
            foreach (var name in names)
            {
                if (request.Enabled)
                    enabled.Add(name);
                else
                    enabled.Remove(name);
            }

            await mods.WriteEnabledAsync(enabled, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.Unresolvable, exception.Message);
        }

        var after = await SingleProfileAsync(ct).ConfigureAwait(false);
        return after with { Edit = Edits };
    }

    /// <inheritdoc />
    public Task<ContentProfile> ReorderAsync(
        ContentOrderRequest request,
        CancellationToken ct = default) =>
        throw Unsupported(
            "order",
            "tModLoader's enabled.json is an enabled set, not a load order.");

    /// <inheritdoc />
    public Task<ContentProfile> SortAsync(
        ContentSortRequest request,
        CancellationToken ct = default) =>
        throw Unsupported("sort", "tModLoader has no game-owned load order to compute.");

    private static ContentCapabilityException Unsupported(string verb, string detail) =>
        new(ContentErrorCodes.EditUnsupported,
            $"Terraria does not let the launcher {verb} its content. {detail}");

    private async Task<ContentProfile> SingleProfileAsync(CancellationToken ct) =>
        (await ListProfilesAsync(ct).ConfigureAwait(false)).FirstOrDefault()
        ?? throw new ContentCapabilityException(
            ContentErrorCodes.NoInstance,
            "tModLoader is not installed, so there is no content profile to edit.");

    private static string Spec(ContentSelection selection)
    {
        if (!TryParse(selection.PackageId, out var workshopId, out var internalName))
        {
            throw new ContentCapabilityException(
                ContentErrorCodes.InvalidPackage,
                $"'{selection.PackageId}' is not a workshop:<id> or tmodloader:<name> selection.");
        }

        return workshopId?.ToString(CultureInfo.InvariantCulture) ?? internalName!;
    }

    private static bool TryParse(
        string packageId,
        out ulong? workshopId,
        out string? internalName)
    {
        workshopId = null;
        internalName = null;
        if (string.IsNullOrWhiteSpace(packageId))
            return false;
        const string WorkshopPrefix = "workshop:";
        const string ModPrefix = "tmodloader:";
        if (packageId.StartsWith(WorkshopPrefix, StringComparison.OrdinalIgnoreCase)
            && ulong.TryParse(
                packageId.AsSpan(WorkshopPrefix.Length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var id))
        {
            workshopId = id;
            return true;
        }

        if (packageId.StartsWith(ModPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var name = packageId[ModPrefix.Length..];
            if (TerrariaModName.Validate(name) is null)
            {
                internalName = name;
                return true;
            }
        }

        return false;
    }

    private static void EnsureInstance(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)
            || string.Equals(instanceId, ContentInstanceIds.Single, StringComparison.Ordinal))
        {
            return;
        }

        throw new ContentCapabilityException(
            ContentErrorCodes.NoInstance,
            $"Terraria has one content profile '{ContentInstanceIds.Single}', not '{instanceId}'.");
    }

    private static void CheckPin(
        ContentSelection selection,
        string? currentVersion,
        List<ContentConflict> conflicts)
    {
        if (string.IsNullOrWhiteSpace(selection.Version))
            return;
        if (string.IsNullOrWhiteSpace(currentVersion)
            || string.Equals(currentVersion, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            conflicts.Add(ConflictKindMap.Conflict(
                selection.PackageId,
                ConflictUnverifiable,
                $"The catalog has no current version for '{selection.PackageId}', so the pin "
                + $"'{selection.Version}' cannot be verified. Steam can only install the current item."));
            return;
        }
        if (!string.Equals(
                selection.Version.Trim(),
                currentVersion,
                StringComparison.OrdinalIgnoreCase))
        {
            conflicts.Add(ConflictKindMap.Conflict(
                selection.PackageId,
                ConflictVersion,
                $"The pinned version '{selection.Version}' is not the current Workshop version "
                + $"'{currentVersion}'. Steam can only install the current item."));
        }
    }

    private static void EnsureSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return;
        if (string.Equals(source, "catalog", StringComparison.OrdinalIgnoreCase)
            || string.Equals(source, "workshop", StringComparison.OrdinalIgnoreCase)
            || string.Equals(source, "steam", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new ContentCapabilityException(
            ContentErrorCodes.Unresolvable,
            $"Unknown tModLoader content source '{source}'. Use catalog, workshop or steam.");
    }

    private static ContentEntry Entry(TerrariaMod mod)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["internalName"] = mod.Name,
            ["source"] = mod.Source,
        };
        if (mod.WorkshopId is { } workshopId)
            facts["workshopId"] = workshopId.ToString(CultureInfo.InvariantCulture);
        var id = mod.WorkshopId is { } value
            ? $"workshop:{value.ToString(CultureInfo.InvariantCulture)}"
            : $"tmodloader:{mod.Name}";
        return new ContentEntry(
            id,
            mod.DisplayName,
            ContentKinds.Mod,
            mod.Version,
            mod.Source,
            Enabled: mod.Enabled)
        {
            Facts = facts,
        };
    }

    private static ContentPackage Package(TerrariaModInfo mod) => new(
        $"workshop:{mod.WorkshopId.ToString(CultureInfo.InvariantCulture)}",
        mod.DisplayName,
        ContentKinds.Mod,
        mod.Version,
        Source: "workshop")
    {
        Dependencies = mod.References
            .Select(reference => new ContentPackageDependency($"tmodloader:{reference}"))
            .ToArray(),
        Facts = Facts(mod),
    };

    private static ContentPackage Package(TerrariaMod mod)
    {
        var workshopId = mod.WorkshopId
            ?? throw new InvalidOperationException(
                $"The installed mod '{mod.Name}' has no Workshop id.");
        return new ContentPackage(
            $"workshop:{workshopId.ToString(CultureInfo.InvariantCulture)}",
            mod.DisplayName,
            ContentKinds.Mod,
            mod.Version,
            Source: mod.Source)
        {
            Facts = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["internalName"] = mod.Name,
                ["workshopId"] = workshopId.ToString(CultureInfo.InvariantCulture),
            },
        };
    }

    private static IReadOnlyDictionary<string, string> Facts(TerrariaModInfo mod)
    {
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["internalName"] = mod.InternalName,
            ["workshopId"] = mod.WorkshopId.ToString(CultureInfo.InvariantCulture),
        };
        if (mod.Versions.Count > 0)
        {
            facts["tModLoaderVersions"] = string.Join(
                ", ",
                mod.Versions
                    .Select(version => version.TModLoaderVersion)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
        }

        return facts;
    }

    private sealed class StageProgress(IProgress<ContentApplyProgress>? inner)
        : IProgress<TerrariaProgress>
    {
        public void Report(TerrariaProgress value)
        {
            if (inner is null)
                return;
            var stage = value.Stage.Contains("enabled", StringComparison.OrdinalIgnoreCase)
                ? ContentApplyStages.Write
                : ContentApplyStages.Download;
            inner.Report(new ContentApplyProgress(stage, Fraction: value.Fraction));
        }
    }
}
