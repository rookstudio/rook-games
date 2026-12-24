using System.Security.Cryptography;
using Re.Abi;
using Re.Application;
using Re.Application.Execution;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft;

/// <summary>Modpack operations backed by one Minecraft plugin. Inspection is always available and
/// mutates nothing; every command is registered from its attribute, while import, export, install
/// and search refuse at execution time when this build wired no reconciliation workflow or HTTP
/// browser, because an import records a pending desired revision and then materializes its declared
/// downloads as governed kernel fetches — never a direct-FS unpack.</summary>
internal sealed class PackProductPlugin(
    MinecraftPlugin minecraft,
    IReconciliationWorkflow? reconciliation = null,
    KernelWorkspace? workspace = null,
    IProgress<OperationProgress>? progress = null,
    InstanceIconStore? icons = null,
    ModrinthPackBrowser? browser = null,
    string? browserCache = null,
    MinecraftContentDeployment? deployment = null,
    CurseForgePackBrowser? curseForgeBrowser = null,
    MinecraftPackLifecycle? lifecycle = null,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.pack");
    private IStore? _store;
    private IJobs? _jobs;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IPackOperations>(_ => new PackOperationsAdapter(
            new MinecraftInstanceRegistry(Store()),
            reconciliation is null ? null : minecraft.PackRegistry(InstanceFileProbe(workspace)),
            reconciliation,
            workspace,
            minecraft.CurseForgePackResolver(),
            minecraft.CreateModRegistry(Store()),
            reconciliation is null || _jobs is null
                ? null
                : new ReconciliationOperationWorkflow(
                    new OperationOrchestrator(_jobs, progress: progress), reconciliation),
            icons,
            browser,
            browserCache,
            deployment,
            curseForgeBrowser,
            lifecycle,
            selectedFiles,
            scratchDirectory));
        builder.Export<Re.Module.Minecraft.IInstanceListing>(_ =>
            new MinecraftInstanceListing(new MinecraftInstanceRegistry(Store())));

        // The assembly scan registers every attributed pack command exactly once. An import,
        // export, install or search still refuses at execution time when this build wired no
        // reconciliation workflow or HTTP browser.
        builder.AddCommandsFromAssembly(
            typeof(PackProductPlugin).Assembly, typeof(IPackOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        _jobs = context.Jobs;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The product pack store is not active.");

    // Reports whether an instance-relative fs target already holds bytes in the materialized world,
    // so a pack import can require --replace for an override that would overwrite a real file rather
    // than only one the archive itself declares present. Null when this build has no world to read.
    internal static Func<string, bool>? InstanceFileProbe(KernelWorkspace? workspace) =>
        workspace is null ? null : logical => WorldFileExists(workspace.World, logical);

    private static bool WorldFileExists(string world, string logicalTarget)
    {
        var segments = logicalTarget.Split(
            ['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length != 0 && File.Exists(Path.Combine([world, .. segments]));
    }
}

/// <summary>Adapts modpack inspection, import, and export to product command results. An import
/// inspects an archive purely, records a pending revision, applies the reconciliation that fetches
/// its declared files, and only on a full success promotes the exact pending generation to active —
/// a refused or partial apply leaves it pending, so a launch never trusts an unmaterialized pack. A
/// pack whose files it cannot yet fully materialize is refused with a typed diagnostic, never
/// silently narrowed.</summary>
internal sealed class PackOperationsAdapter(
    MinecraftInstanceRegistry instances,
    MinecraftPackRegistry? packs = null,
    IReconciliationWorkflow? reconciliation = null,
    KernelWorkspace? workspace = null,
    Re.Eco.Minecraft.Packs.CurseForge.ICurseForgePackResolver? curseForge = null,
    Re.Eco.Minecraft.Mods.MinecraftModRegistry? mods = null,
    ReconciliationOperationWorkflow? operations = null,
    InstanceIconStore? icons = null,
    ModrinthPackBrowser? browser = null,
    string? browserCache = null,
    MinecraftContentDeployment? deployment = null,
    CurseForgePackBrowser? curseForgeBrowser = null,
    MinecraftPackLifecycle? lifecycle = null,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null,
    Func<string, CancellationToken, Task>? rollbackCreatedInstance = null) : IPackOperations
{
    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly Func<string, CancellationToken, Task>? _rollbackCreatedInstance =
        rollbackCreatedInstance;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(workspace?.Root ?? ".", ".rook-minecraft-scratch")
        : Path.GetFullPath(scratchDirectory);
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("pack.inspect", PackInspectInput value) => await InspectAsync(value, ct),
                ("pack.import", PackImportInput value) => await ImportAsync(value, ct),
                ("pack.export", PackExportInput value) => await ExportAsync(value, ct),
                ("pack.search", PackSearchInput value) => await SearchAsync(value, ct),
                ("pack.install", PackInstallInput value) => await InstallAsync(value, ct),
                ("pack.update", PackUpdateInput value) => await UpdateAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Pack operation '{operation}' is not available in this build."),
            };
        }
        catch (PackCompatibilityException exception)
        {
            return ProductCommandResult.Refusal(
                "minecraft.pack.compatibility", exception.Message);
        }
        catch (PackResolutionException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.resolution"),
                new ResultField("Error", exception.Message),
            ])
            {
                Error = new ProductError("pack.resolution", exception.Message),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> InspectAsync(
        PackInspectInput input,
        CancellationToken ct)
    {
        var source = Path.GetFullPath(input.File);
        using var staged = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var pack = await InspectPackAsync(staged.Path, input.AllowSources, ct);
        var fields = new[]
        {
            new ResultField("Format", pack.Format),
            new ResultField("Name", pack.Name),
            new ResultField("Version", pack.Version),
            new ResultField("Components", string.Join(", ", pack.ComponentRoots.Select(
                root => $"{root.Uid} {root.Version}"))),
            new ResultField("Downloads", pack.Downloads.Count.ToString()),
            new ResultField("Overrides", pack.Overrides.Count.ToString()),
            new ResultField("Conflicts", pack.Conflicts.Count == 0
                ? "none"
                : string.Join("; ", pack.Conflicts)),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"{pack.Name} {pack.Version}", fields),
            new LauncherPackView(
                pack.Format,
                pack.Name,
                pack.Version,
                pack.ComponentRoots
                    .Select(root => $"{root.Uid} {root.Version}")
                    .ToArray(),
                pack.Downloads.Count,
                pack.Overrides.Count,
                pack.Conflicts.ToArray()));
    }

    private async Task<ProductCommandResult> SearchAsync(
        PackSearchInput input,
        CancellationToken ct)
    {
        var provider = input.Provider ?? PackProvider.Modrinth;
        if (!SourceConsent.GrantsAny(input.AllowSources))
            return ProductCommandResult.Failure(provider == PackProvider.CurseForge
                ? "Searching CurseForge reads its catalogue over the network; re-run with "
                    + "--allow-sources all (or the CurseForge API host prefix) to permit it."
                : "Searching Modrinth reads its catalogue over the network; re-run with "
                    + "--allow-sources all (or the Modrinth API host prefix) to permit it.");

        IReadOnlyList<ModpackSearchHit> hits;
        if (provider == PackProvider.CurseForge)
        {
            if (curseForgeBrowser is null)
                return CurseForgeKeyRefusal("search");
            hits = await curseForgeBrowser.SearchAsync(
                input.Query,
                input.Limit ?? 20,
                input.Minecraft,
                LoaderTag(input.Loader),
                ct).ConfigureAwait(false);
        }
        else
        {
            if (browser is null)
                return ProductCommandResult.Failure("Modpack search is not available in this build.");
            hits = await browser.SearchAsync(
                input.Query,
                input.Limit ?? 20,
                input.Minecraft,
                LoaderTag(input.Loader),
                ct).ConfigureAwait(false);
        }

        if (hits.Count == 0)
            return ProductCommandResult.Success("Modpacks", "none")
                with { Payload = new MinecraftPackSearchView([]) };

        var fields = hits.Select(hit => new ResultField(
            hit.ProjectId,
            $"{hit.Title} by {hit.Author ?? "unknown"} — {hit.Downloads} downloads"
            + (hit.Summary is null ? string.Empty : $"; {hit.Summary}"))).ToArray();
        var view = ProductPresentation.Table(
            provider == PackProvider.CurseForge ? "CurseForge modpacks" : "Modrinth modpacks",
            ["Project", "Name", "Author", "Downloads"],
            hits.Select(hit => new[]
            {
                ProductPresentation.Cell(hit.ProjectId, Emphasis.Muted),
                ProductPresentation.Cell(hit.Title),
                ProductPresentation.Cell(hit.Author ?? "unknown", Emphasis.Muted),
                ProductPresentation.Cell(hit.Downloads.ToString(), Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view, new MinecraftPackSearchView(hits));
    }

    // A CurseForge install discovers and downloads through the keyed API, so a keyless build must
    // refuse before it records anything or sends a request that can only fail.
    private static ProductCommandResult CurseForgeKeyRefusal(string operation) =>
        ProductCommandResult.Refusal(
            "minecraft.pack.curseforge.key",
            $"CurseForge modpack {operation} needs a configured CurseForge API key "
            + "(RELIB_CURSEFORGE_API_KEY). Set one and re-run; no request was sent.");

    /// <summary>Resolves a modpack from the selected catalogue, downloads its exact archive, and
    /// hands it to the same import path a local archive uses. The archive remains in the pack cache,
    /// so a retry or a second install does not re-download it. A CurseForge archive is inspected
    /// through the keyed resolver the import path already wires, so its declared files resolve to
    /// governed downloads instead of failing on a manifest that names only numeric ids.</summary>
    private async Task<ProductCommandResult> InstallAsync(
        PackInstallInput input,
        CancellationToken ct) =>
        await InstallCoreAsync(input, createNewOnly: false, tracker: null, ct: ct)
            .ConfigureAwait(false);

    /// <summary>Creates one entirely new instance from a provider pack. An existing instance name
    /// is refused before any request, the verified provider archive is downloaded and imported
    /// through the same staged path as <c>pack install</c>, and a created instance is rolled back
    /// when the import does not complete. Returns the actual durable instance id.</summary>
    internal async Task<(string? InstanceId, ProductCommandResult Result)> InstallNewInstanceAsync(
        PackInstallInput input,
        CancellationToken ct)
    {
        var displayName = (input.Instance ?? string.Empty).Trim();
        if (displayName.Length == 0)
            return (null, ProductCommandResult.Failure("Enter a name for the new instance."));
        string id;
        try
        {
            MinecraftInstanceRules.DisplayName(displayName, nameof(input.Instance));
            id = MinecraftInstanceRules.CreateId(displayName, nameof(input.Instance));
        }
        catch (ArgumentException exception)
        {
            return (null, ProductCommandResult.Failure(exception.Message));
        }
        try
        {
            var existing = await instances.GetAsync(displayName, ct).ConfigureAwait(false);
            existing ??= await instances.GetAsync(id, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                return (null, ProductCommandResult.Failure(
                    $"Minecraft instance '{existing.Id}' already exists; choose a different name "
                    + "for the new instance."));
            }
        }
        catch (MinecraftInstanceAmbiguousException exception)
        {
            return (null, ProductCommandResult.Failure(exception.Message));
        }
        if (workspace is not null)
        {
            var storageRoot = PathSafety.CombineWithin(
                workspace.World, $"eco.minecraft/instance/{id}");
            if (Directory.Exists(storageRoot) || File.Exists(storageRoot))
            {
                return (null, ProductCommandResult.Failure(
                    $"A Minecraft storage folder already exists for '{id}'; choose a different "
                    + "name for the new instance."));
            }
        }

        var tracker = new PackInstallTracker();
        try
        {
            var result = await InstallCoreAsync(
                input with { Instance = displayName }, createNewOnly: true, tracker: tracker, ct: ct)
                .ConfigureAwait(false);
            if (!result.Succeeded && tracker.CreatedInstanceId is { } failedId)
            {
                await RollbackCreatedAsync(failedId, CancellationToken.None).ConfigureAwait(false);
                return (null, result);
            }
            return (result.Succeeded ? tracker.CreatedInstanceId : null, result);
        }
        catch
        {
            if (tracker.CreatedInstanceId is { } createdId)
                await RollbackCreatedAsync(createdId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<ProductCommandResult> InstallCoreAsync(
        PackInstallInput input,
        bool createNewOnly,
        PackInstallTracker? tracker,
        CancellationToken ct)
    {
        var provider = input.Provider ?? PackProvider.Modrinth;
        if (!SourceConsent.GrantsAny(input.AllowSources))
            return ProductCommandResult.Failure(provider == PackProvider.CurseForge
                ? "Installing a CurseForge modpack reads its catalogue and downloads its archive; "
                    + "re-run with --allow-sources all (or the CurseForge host prefixes) to permit it."
                : "Installing a Modrinth modpack reads its catalogue and downloads its archive; "
                    + "re-run with --allow-sources all (or the Modrinth host prefixes) to permit it.");
        if (provider == PackProvider.CurseForge)
        {
            if (curseForgeBrowser is null)
                return CurseForgeKeyRefusal("installation");
            if (browserCache is null)
                return ProductCommandResult.Failure(
                    "Modpack installation is not available in this build.");
        }
        else if (browser is null || browserCache is null)
        {
            return ProductCommandResult.Failure("Modpack installation is not available in this build.");
        }
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                "Modpack installation needs the reconciliation workflow, which this build did not "
                + "wire; use 'pack inspect' and 'pack import' instead.");

        ModpackVersion version;
        if (provider == PackProvider.CurseForge)
        {
            // CurseForge projects and files are numeric ids; a slug is not resolvable here, so the
            // refusal names the expected shape rather than sending a request that cannot match.
            if (!int.TryParse(input.Project.Trim(), out var projectId) || projectId <= 0)
                throw new PackResolutionException(
                    $"CurseForge modpack '{input.Project}' is not a numeric project id; use the id "
                    + "CurseForge shows in the pack's URL.");
            int? fileId = null;
            if (!string.IsNullOrWhiteSpace(input.Version))
            {
                if (!int.TryParse(input.Version.Trim(), out var parsed) || parsed <= 0)
                    throw new PackResolutionException(
                        $"CurseForge --version-id '{input.Version}' is not a numeric file id.");
                fileId = parsed;
            }
            version = await curseForgeBrowser!.ResolveAsync(
                projectId,
                fileId,
                input.Minecraft,
                LoaderTag(input.Loader),
                ct).ConfigureAwait(false);
        }
        else
        {
            version = await browser!.ResolveAsync(
                input.Project,
                input.Version,
                input.Minecraft,
                LoaderTag(input.Loader),
                ct).ConfigureAwait(false);
        }

        var archive = provider == PackProvider.CurseForge
            ? await curseForgeBrowser!.DownloadAsync(version, browserCache!, ct).ConfigureAwait(false)
            : await browser!.DownloadAsync(version, browserCache!, ct).ConfigureAwait(false);
        var provenance = new MinecraftPackProvenance(
            version.Provider,
            string.IsNullOrWhiteSpace(version.ProjectId) ? input.Project.Trim() : version.ProjectId,
            version.VersionId,
            PublishedDigest(version.Hashes),
            version.Name);
        // The import path records the pending revision, stages overrides from this archive and
        // applies its downloads. Provenance is resolved here first so a new instance is created with
        // the identity of the pack it was installed from, and the same identity is written after a
        // successful confirm.
        var imported = await ImportCoreAsync(
            new PackImportInput(
                archive,
                input.Instance,
                input.AllowSources,
                input.Replace,
                input.AllowUserData,
                input.Background),
            provenance,
            stagedArchivePath: null,
            digestArchivePath: null,
            ct: ct,
            tracker: tracker,
            createNewOnly: createNewOnly).ConfigureAwait(false);

        var fields = new List<ResultField>
        {
            new("Project", version.ProjectId),
            new("Version", $"{version.Name} ({version.VersionNumber})"),
            new("Archive", archive),
        };
        fields.AddRange(imported.Fields);
        return imported.Succeeded
            ? new RichProductResult(
                true, fields, ProductPresentation.Panel("Modpack installed", fields), imported.Payload)
                { SchemaVersion = imported.SchemaVersion }
            : new ProductCommandResult(false, fields, imported.Payload)
            {
                Error = imported.Error,
                SchemaVersion = imported.SchemaVersion,
            };
    }

    // The lowercase token Modrinth uses for a loader's category. A null loader leaves the search
    // unfiltered rather than guessing the selected instance's loader.
    private static string? LoaderTag(LoaderKind? loader) => loader switch
    {
        LoaderKind.Fabric => "fabric",
        LoaderKind.Quilt => "quilt",
        LoaderKind.Forge => "forge",
        LoaderKind.NeoForge => "neoforge",
        LoaderKind.LiteLoader => "liteloader",
        _ => null,
    };

    /// <summary>Updates an instance from its recorded Modrinth pack through the generation-aware
    /// pack lifecycle: resolve a newer compatible version, import/apply it with publisher-owned
    /// overrides only, and retain the previous generation. The check, download and state mutation
    /// all live in <see cref="MinecraftPackLifecycle"/>; this adapter validates the legacy command
    /// surface and renders the outcome.</summary>
    private async Task<ProductCommandResult> UpdateAsync(
        PackUpdateInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        if (instance.Pack is not { } recorded)
            return ProductCommandResult.Refusal(
                "minecraft.pack.update.provenance",
                $"Minecraft instance '{instance.Id}' records no modpack origin, so there is nothing "
                + "to update. Import a pack with 'pack import' or install one with 'pack install' "
                + "first.");
        if (!string.Equals(recorded.Format, "modrinth", StringComparison.OrdinalIgnoreCase))
            return ProductCommandResult.Refusal(
                "minecraft.pack.update.format",
                $"Instance '{instance.Id}' was imported from a {recorded.Format} pack, which records "
                + "no Modrinth project to resolve. Only an instance installed with 'pack install' "
                + "can be updated from Modrinth.");
        if (string.IsNullOrWhiteSpace(recorded.ProjectId))
            return ProductCommandResult.Refusal(
                "minecraft.pack.update.provenance",
                $"Instance '{instance.Id}' records a Modrinth pack without a project id, so no "
                + "version can be resolved. Re-install the pack to refresh its provenance.");
        if (!SourceConsent.GrantsAny(input.AllowSources))
            return ProductCommandResult.Failure(
                "Updating a Modrinth modpack reads its catalogue and downloads its archive; re-run "
                + "with --allow-sources all (or the Modrinth host prefixes) to permit it.");
        if (!input.Confirmed)
            return ProductCommandResult.Failure(
                $"Updating the modpack of '{input.Instance}' writes the instance; re-run with --yes "
                + "to proceed.");
        if (browser is null || browserCache is null)
            return ProductCommandResult.Failure("Modpack update is not available in this build.");
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                "Modpack update needs the reconciliation workflow, which this build did not wire.");
        if (lifecycle is null)
            return ProductCommandResult.Failure(
                "Modpack update needs the pack lifecycle, which this build did not wire.");

        ContentPackResult result;
        try
        {
            result = await lifecycle.UpdateModrinthAsync(
                    instance.Id,
                    input.Version,
                    input.Confirmed,
                    SourceConsent.GrantsAny(input.AllowSources),
                    progress: null,
                    ct)
                .ConfigureAwait(false);
        }
        catch (ContentPackException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }

        var updated = await instances.GetAsync(instance.Id, ct).ConfigureAwait(false) ?? instance;
        var updatedPack = updated.Pack ?? recorded;
        if (string.Equals(result.FromVersion, result.ToVersion, StringComparison.Ordinal))
        {
            var current = new[]
            {
                new ResultField("Instance", instance.Id),
                new ResultField("Project", updatedPack.ProjectId),
                new ResultField("Version", updatedPack.Version),
                new ResultField("Status", "Up to date"),
            };
            return new RichProductResult(
                true, current,
                ProductPresentation.Panel($"Up to date: {updatedPack.ProjectId}", current),
                null);
        }

        var state = packs is null
            ? null
            : await packs.GetAsync(instance.Id, ct).ConfigureAwait(false);
        var active = state?.ActiveEntry;
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Operation", "pack update"),
            new ResultField("Project", updatedPack.ProjectId),
            new ResultField("From", result.FromVersion ?? recorded.Version),
            new ResultField("Version", result.ToVersion ?? updatedPack.Version),
            new ResultField("Digest", active?.Provenance.Digest ?? updatedPack.Digest),
            new ResultField("Generation", active?.Generation ?? "unknown"),
        };
        return new RichProductResult(
            true, fields,
            ProductPresentation.Panel(
                $"Updated {updatedPack.ProjectId} {result.FromVersion ?? recorded.Version} -> "
                + $"{result.ToVersion ?? updatedPack.Version}", fields),
            null);
    }

    /// <summary>The identity of a locally read archive: its format and the pack's own declared
    /// project slug and version id, plus a digest of the exact file that was inspected. The digest is
    /// computed here rather than taken from the manifest because the archive itself is what the
    /// instance was built from.</summary>
    private static async Task<MinecraftPackProvenance> LocalProvenanceAsync(
        InspectedPack pack,
        string archivePath,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return new MinecraftPackProvenance(
            pack.Format, pack.ProjectId, pack.Version,
            "sha256:" + Convert.ToHexStringLower(digest), pack.Name);
    }

    // The strongest publisher digest a resolved version carries, in the platform's
    // algorithm-prefixed form so a recorded provenance digest reads the same as any other promise.
    private static string PublishedDigest(IReadOnlyDictionary<string, string> hashes)
    {
        foreach (var algorithm in new[] { "sha512", "sha256", "sha1" })
        {
            if (hashes.TryGetValue(algorithm, out var value) && value.Length != 0)
                return algorithm + ":" + value.ToLowerInvariant();
        }
        return string.Empty;
    }

    private Task<ProductCommandResult> ImportAsync(
        PackImportInput input,
        CancellationToken ct) =>
        ImportCoreAsync(
            input,
            resolvedProvenance: null,
            stagedArchivePath: null,
            digestArchivePath: null,
            ct: ct);

    /// <summary>Imports an archive the caller has already staged (and possibly re-rooted from a
    /// nested archive folder). <paramref name="digestArchivePath"/> names the original archive whose
    /// digest becomes the recorded provenance when normalization wrote a derived copy.</summary>
    internal Task<ProductCommandResult> ImportStagedAsync(
        PackImportInput input,
        string stagedArchivePath,
        string? digestArchivePath,
        CancellationToken ct) =>
        ImportCoreAsync(
            input,
            resolvedProvenance: null,
            stagedArchivePath,
            digestArchivePath,
            ct: ct);

    /// <summary>Inspects the archive, records a pending pack revision, stages its overrides from the
    /// archive, applies its downloads through reconciliation, and confirms the exact revision and
    /// generation active on a full success. Overrides stage first so their bytes are in the content
    /// store before the install plan names them; a generation is promoted active only once both its
    /// overrides and its downloads landed, so a failure at either step leaves it pending.
    /// <paramref name="resolvedProvenance"/> carries the identity of a pack the caller already
    /// resolved over the network (<c>pack install</c>); a local import leaves it null and the
    /// archive itself is hashed.</summary>
    private async Task<ProductCommandResult> ImportCoreAsync(
        PackImportInput input,
        MinecraftPackProvenance? resolvedProvenance,
        string? stagedArchivePath,
        string? digestArchivePath,
        CancellationToken ct,
        PackInstallTracker? tracker = null,
        bool createNewOnly = false)
    {
        var registry = Registry();
        if (reconciliation is null)
            return ProductCommandResult.Failure("Pack import is not available in this build.");

        // Refuse a background request up front, before the import records a pending revision and
        // stages overrides into the content store that would otherwise linger unapplied.
        if (input.Background)
        {
            return ProductCommandResult.Failed(new ProductError(
                "minecraft.background-unavailable",
                "Background operations are not available in this build."));
        }

        using var stagedInput = resolvedProvenance is null && stagedArchivePath is null
            ? await MinecraftStagedInput.StageAsync(
                Path.GetFullPath(input.File), _selectedFiles, _scratchDirectory, ct)
                .ConfigureAwait(false)
            : null;
        var archivePath = stagedArchivePath ?? stagedInput?.Path ?? Path.GetFullPath(input.File);
        var pack = await InspectPackAsync(archivePath, input.AllowSources, ct);
        if (pack.Downloads.Count > 0 && !SourceConsent.GrantsAny(input.AllowSources))
        {
            return ProductCommandResult.Failure(
                $"Pack '{pack.Name}' {pack.Version} declares {pack.Downloads.Count} download(s); "
                + "re-run with --allow-sources all (or the declared host prefixes) to permit them.");
        }
        var provenance = resolvedProvenance
            ?? await LocalProvenanceAsync(pack, digestArchivePath ?? archivePath, ct)
                .ConfigureAwait(false);
        var instance = await ImportTargetAsync(
            input.Instance, pack, provenance, ct, tracker, createNewOnly);

        // Adopt the modpack's own bundled icon for the instance's terminal preview, overwriting any
        // prior one. Best-effort and only when an icon store is wired (never under --json); a pack
        // with no bundled icon keeps its procedural fallback.
        icons?.ExtractFromArchive(instance, archivePath);

        var options = new PackImportOptions(input.AllowUserData, input.Replace);
        var pending = await registry.ImportAsync(
                instance,
                pack,
                options,
                new PackProvenance(
                    provenance.Format,
                    provenance.ProjectId,
                    provenance.Version,
                    provenance.Digest,
                    provenance.Name),
                ct)
            .ConfigureAwait(false);

        // Overrides are staged from the local archive the person named, not fetched: their bytes live
        // only in that file. Staging happens before the install pass so the content store holds each
        // override under its own digest by the time the install plan names it: the plan re-materializes
        // a publisher-owned override from the store (so a later repair can restore a deleted one), and
        // that store step is already satisfied here rather than reaching for the archive again. A
        // failed staging leaves the generation pending, so a launch keeps trusting the old one.
        if (pending.Recipe.Overrides.Count > 0)
        {
            var overrideSteps = await registry.OverrideStepsAsync(instance, pending.Recipe, ct)
                .ConfigureAwait(false);
            var staged = await reconciliation.StageOverridesAsync(
                new ReconciliationTarget(instance, MinecraftPlugin.Kind),
                archivePath, overrideSteps, ct).ConfigureAwait(false);
            if (!staged.Succeeded)
            {
                var failed = staged.Failed.Count == 0
                    ? "none"
                    : string.Join("; ", staged.Failed.Select(failure =>
                        $"{failure.Step.Value}: {failure.Code}"));
                var message = failed == "none"
                    ? "The pack override staging did not complete."
                    : $"The pack override staging failed: {failed}";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", "pack import"),
                    new ResultField("Status", staged.Status.ToString()),
                    new ResultField("Stage", "overrides"),
                    new ResultField("Failed", failed),
                ])
                {
                    Error = new ProductError("minecraft.pack.overrides-failed", message),
                };
            }
        }

        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            SourceConsent.Parse(input.AllowSources),
            []);
        // An import materializes the pack's declared downloads — a full game plus every mod. Route it
        // through the operation workflow so its speed and ETA draw live on stderr, exactly as instance
        // install does; fall back to the plain workflow only in a build that wired no jobs service.
        ReconciliationApplyResult applied;
        string? operationId = null;
        if (operations is not null)
        {
            var outcome = await operations.InstallAsync(
                $"pack:import:{instance}", request, ct).ConfigureAwait(false);
            if (outcome.Value is not { } value)
            {
                var message = $"The pack import operation did not complete ({outcome.Status}).";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", "pack import"),
                    new ResultField("Status", outcome.Status.ToString()),
                ])
                {
                    Error = new ProductError("minecraft.operation-failed", message),
                };
            }
            applied = value;
            operationId = outcome.OperationId;
        }
        else
        {
            applied = await reconciliation.InstallAsync(request, ct).ConfigureAwait(false);
        }
        if (!applied.Succeeded)
        {
            var failed = applied.Failed.Count == 0
                ? "none"
                : string.Join("; ", applied.Failed.Select(failure =>
                    $"{failure.Step.Value}: {failure.Code}"));
            var message = failed == "none"
                ? $"The pack import did not complete ({applied.Status})."
                : $"The pack import failed: {failed}";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance),
                new ResultField("Operation", "pack import"),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", failed),
            ])
            {
                Error = new ProductError("minecraft.pack.import-failed", message),
            };
        }

        if (deployment is not null)
        {
            try
            {
                var plan = await deployment.PlanAsync(
                        instance, ContentDeploymentMethods.Copy, ct)
                    .ConfigureAwait(false);
                await deployment.ApplyAsync(
                    new ContentDeploymentRequest(
                        instance,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: plan.PlanHash),
                    progress: null,
                    ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", "pack import"),
                    new ResultField("Stage", "file deployment"),
                    new ResultField("Error code", ContentErrorCodes.NoApply),
                    new ResultField("Error", exception.Message),
                ])
                {
                    Error = new ProductError(ContentErrorCodes.NoApply, exception.Message),
                };
            }
        }
        if (pending.Recipe.Downloads.Any(d => PackGenerationSteps.AssetKind(d.Target) is not null))
        {
            var target = await instances.GetAsync(instance, ct).ConfigureAwait(false);
            if (workspace is null || target is null)
                return ProductCommandResult.Failure("The instance folder is unavailable.");
            await PackAssetDelivery.SeedAsync(workspace, target.StorageRoot, pending.Recipe, ct)
                .ConfigureAwait(false);
        }
        var active = await registry.ConfirmAppliedAsync(
            instance, pending.State.Revision, pending.Recipe.Generation, ct).ConfigureAwait(false);
        // The generation is active only now, so this is the first point at which recording where the
        // pack came from is true of the instance. A failed apply returned above and leaves the old
        // provenance untouched alongside the old active generation.
        await instances.SetPackAsync(instance, provenance, ct).ConfigureAwait(false);
        var fields = new[]
        {
            new ResultField("Instance", instance),
            new ResultField("Operation", "pack import"),
            new ResultField("Pack", $"{pack.Name} {pack.Version}"),
            new ResultField("Revision", active.Revision.ToString()),
            new ResultField("Generation", pending.Recipe.Generation),
            new ResultField("Downloads", pending.Recipe.Downloads.Count.ToString()),
            new ResultField("Overrides", pending.Recipe.Overrides.Count.ToString()),
            new ResultField("Applied", applied.Applied.ToString()),
        };
        // Only an import that ran through the operation workflow has a hosted id to name; the plain
        // workflow path leaves the payload off rather than inventing one no surface can attach to.
        LauncherPackImportView? payload = operationId is null
            ? null
            : new LauncherPackImportView(
                instance,
                operationId,
                applied.Status.ToString(),
                applied.Outcome.ToString(),
                applied.Applied,
                applied.Skipped,
                applied.Succeeded,
                applied.Failed
                    .Select(failure => new LauncherFailureView(failure.Step.Value, failure.Code))
                    .ToArray());
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Imported {pack.Name} {pack.Version}", fields),
            payload);
    }

    /// <summary>Exports the active generation of one instance as a deterministic modpack, read purely
    /// from durable state. Only a materialized generation an apply confirmed is exportable; a pending
    /// or absent one is refused.</summary>
    private async Task<ProductCommandResult> ExportAsync(
        PackExportInput input,
        CancellationToken ct)
    {
        var registry = Registry();
        var instance = await instances.GetAsync(input.Instance, ct).ConfigureAwait(false);
        if (instance is null)
        {
            var message = $"Minecraft instance '{input.Instance}' does not exist.";
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.instance"),
                new ResultField("Error", message),
            ])
            {
                Error = new ProductError("pack.export.instance", message),
            };
        }

        // An imported pack re-exports the exact generation it was applied from, name and all. An
        // instance built by hand (create then mod add) has no such generation, so its game, loader
        // and active mod set are projected into an equivalent recipe instead — the whole point of
        // export is that a self-built instance can become a shareable pack, not only a round-trip of
        // one that was imported.
        var state = await registry.GetAsync(instance.Id, ct).ConfigureAwait(false);
        PackGenerationRecipe recipe;
        PackProvenance provenance;
        if (state?.Active is { } active)
        {
            recipe = active;
            provenance = state.Provenance;
        }
        else
        {
            var modState = mods is null
                ? null
                : await mods.GetAsync(instance.Id, ct).ConfigureAwait(false);
            recipe = InstancePackProjection.Project(instance, modState?.Active?.Recipe);
            provenance = InstancePackProjection.Provenance(instance);
        }

        var format = input.Format switch
        {
            PackExportFormat.Prism => "prism",
            PackExportFormat.CurseForge => "curseforge",
            _ => "mrpack",
        };

        // Each format embeds a different set of files as bytes: Prism is a byte bundle and embeds
        // every download and override, while mrpack and curseforge name downloads by URL/id and
        // embed only user overrides. Every embedded file's bytes were admitted to the content store
        // under its own digest (a download at apply, an override at import), so the store addresses
        // them by the same promise the recipe carries. Resolve every one before writing a byte: a
        // generation whose bytes the store no longer holds is refused with a typed diagnostic rather
        // than exported as a pack missing the files it is named after.
        Func<string, Stream>? openBlob = null;
        var embedded = PackDesiredStatePlanner.EmbeddedBlobPromises(recipe, format);
        if (embedded.Count != 0)
        {
            if (workspace is null)
                return OverridesUnavailable(input.Instance, embedded.Count);

            var store = new ContentStore(
                workspace.StoreRoots, workspace.StoreCapacities ?? []);
            var missing = embedded.Count(promise => !TryBlob(promise, out var id) || !store.Has(id));
            if (missing != 0)
                return OverridesUnavailable(input.Instance, missing);

            openBlob = promise => File.OpenRead(store.PathOf(BlobId.Parse(promise)));
        }

        byte[] bytes;
        try
        {
            bytes = PackDesiredStatePlanner.Export(recipe, provenance, format, openBlob);
        }
        catch (PackResolutionException exception)
        {
            // A format that cannot represent this generation — a CurseForge export of a set carrying
            // non-CurseForge files, or a loader CurseForge has no manifest spelling for — refuses
            // with a reason rather than writing a pack that lies about its contents.
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.unrepresentable"),
                new ResultField("Error", exception.Message),
            ])
            {
                Error = new ProductError("pack.export.unrepresentable", exception.Message),
            };
        }

        var path = Path.GetFullPath(input.File);
        if (File.Exists(path) && !input.Replace)
        {
            var message = $"'{path}' already exists; choose a new path or pass --replace to overwrite it.";
            var next = $"rl minecraft pack export {instance.Id} {input.File} --replace";
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.exists"),
                new ResultField("Error", message),
                new ResultField("Next", next),
            ])
            {
                Error = new ProductError("pack.export.exists", message, next),
            };
        }

        // A pack is a file a person may hand to someone else. The confined set writes through a
        // sibling temporary file and renames only after every byte is on disk, so an interrupted
        // export never leaves a truncated archive under the requested name. Confining one level
        // above the requested directory makes a directory swapped for a symbolic link a refusal,
        // while the chosen parent remains the trusted root.
        var writtenPath = path;
        if (_selectedFiles is not null)
        {
            var stagedPath = SelectedFileStaging.CreateExportPath(_scratchDirectory, ".archive");
            await File.WriteAllBytesAsync(stagedPath, bytes, ct).ConfigureAwait(false);
            var exported = await SelectedFileStaging.ExportAsync(
                _selectedFiles, stagedPath, path, input.Replace, ct).ConfigureAwait(false);
            writtenPath = exported.Path;
        }
        else
        {
            var directory = Path.GetDirectoryName(path) ?? path;
            var root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory))
                ?? directory;
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            using var set = new ConfinedFileSet(root);
            set.Write(relative, bytes, mode: null, replace: input.Replace);
            await set.CommitAsync(ct).ConfigureAwait(false);
        }

        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Operation", "pack export"),
            new ResultField("Format", format),
            new ResultField("File", writtenPath),
            new ResultField("Generation", recipe.Generation),
            new ResultField("Downloads", recipe.Downloads.Count.ToString()),
            new ResultField("Overrides", recipe.Overrides.Count.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Exported {instance.Id}", fields),
            new LauncherPackExportView(
                instance.Id,
                writtenPath,
                format,
                recipe.Generation,
                recipe.Downloads.Count,
                recipe.Overrides.Count));
    }

    private static ProductCommandResult OverridesUnavailable(string instance, int count) =>
        new(false,
        [
            new ResultField("Error code", "pack.overrides.unavailable"),
            new ResultField("Error",
                $"The active generation of '{instance}' carries {count} override file(s) whose bytes "
                + "the content store no longer holds, so an export would write a pack missing them. "
                + "Re-import the pack to restore them, then export. Refusing rather than writing an "
                + "incomplete pack."),
        ]);

    private static bool TryBlob(string promise, out BlobId id) => BlobId.TryParse(promise, out id);

    /// <summary>Inspects an archive, dispatching by its detected format. An offline format (mrpack,
    /// Prism) is inspected with no consent and no network. A CurseForge pack resolves its files
    /// through the CurseForge API, so it is gated exactly as an install is: no <c>--allow-sources</c>
    /// consent, no network read, and the refusal is stated here rather than found in a log. The
    /// resolver is passed only once consent is granted, so a keyless build still refuses with the
    /// diagnostic that names the missing key.</summary>
    private async Task<Re.Eco.Minecraft.Packs.InspectedPack> InspectPackAsync(
        string archivePath, string? allowSources, CancellationToken ct)
    {
        if (PackArchive.DetectFormat(archivePath) == PackArchive.Format.CurseForge
            && !SourceConsent.GrantsAny(allowSources))
            throw new PackResolutionException(
                "Inspecting a CurseForge pack reads its files' metadata from the CurseForge API over "
                + "the network; re-run with --allow-sources all (or the metadata host prefixes) to "
                + "permit it.");
        return await PackArchive.InspectAsync(archivePath, curseForge, ct).ConfigureAwait(false);
    }

    private MinecraftPackRegistry Registry() => packs
        ?? throw new InvalidOperationException(
            "Pack management is not available in this build.");

    /// <summary>Resolves the instance an import lands in. An explicit <c>--instance</c> that already
    /// exists, or the selected instance when none is named, is imported into as-is after proving its
    /// pinned game and loader match the pack. An explicit <c>--instance</c> that does not exist yet is
    /// created from the pack's declared game and loader, carrying the pack's provenance from the
    /// first write, so importing a downloaded pack yields a playable instance without a separate
    /// <c>instance create</c>; the created instance becomes the selected one when nothing else is.
    /// Omitting <c>--instance</c> with nothing selected stays refused, since there is no name to give
    /// a new instance.</summary>
    private async Task<string> ImportTargetAsync(
        string? requested,
        InspectedPack pack,
        MinecraftPackProvenance provenance,
        CancellationToken ct,
        PackInstallTracker? tracker = null,
        bool createNewOnly = false)
    {
        if (!createNewOnly)
        {
            var existing = requested is null
                ? await instances.SelectedAsync(ct).ConfigureAwait(false)
                : await instances.GetAsync(requested, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                EnsureCompatible(pack, existing);
                await ApplyExtraComponentsAsync(existing.Id, pack, ct).ConfigureAwait(false);
                return existing.Id;
            }
        }
        if (requested is null)
            throw new InvalidOperationException(
                "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");

        var minecraft = pack.ComponentRoots.FirstOrDefault(root => root.Uid == WellKnownUids.Minecraft)
            ?? throw new InvalidOperationException(
                $"Pack '{pack.Name}' declares no Minecraft version, so instance '{requested}' "
                + "cannot be created from it.");
        var loaderRoot = pack.ComponentRoots.FirstOrDefault(root => IsLoaderUid(root.Uid));
        var displayName = requested.Trim();
        var created = await instances.CreateAsync(new CreateMinecraftInstance(
            MinecraftInstanceRules.CreateId(displayName, "instance"),
            displayName,
            minecraft.Version,
            loaderRoot is null ? null : new MinecraftLoader(loaderRoot.Uid, loaderRoot.Version),
            Pack: provenance), ct)
            .ConfigureAwait(false);
        tracker?.MarkCreated(created.Id);
        if (await instances.SelectedAsync(ct).ConfigureAwait(false) is null)
            await instances.SelectAsync(created.Id, ct).ConfigureAwait(false);
        await ApplyExtraComponentsAsync(created.Id, pack, ct).ConfigureAwait(false);
        return created.Id;
    }

    /// <summary>Records the pack's non-loader component pins on the target instance. A Prism
    /// export may pin LWJGL or a patch uid; the game and loader roots have their own instance
    /// fields and are not repeated here. An existing local component with the same uid is replaced
    /// by the pack's metadata pin, because the pack is the newer statement of desired state.</summary>
    private async Task ApplyExtraComponentsAsync(
        string instanceId,
        InspectedPack pack,
        CancellationToken ct)
    {
        var extra = pack.ComponentRoots
            .Where(root => !string.Equals(root.Uid, WellKnownUids.Minecraft, StringComparison.Ordinal))
            .Where(root => !IsLoaderUid(root.Uid))
            .ToArray();
        if (extra.Length == 0)
            return;

        var current = await instances.GetAsync(instanceId, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(instanceId);
        var byUid = current.Components
            .ToDictionary(component => component.Uid, StringComparer.Ordinal);
        foreach (var root in extra)
        {
            byUid[root.Uid] = new MinecraftComponent
            {
                Uid = root.Uid,
                Version = root.Version,
                Enabled = true,
            };
        }
        await instances.SetComponentsAsync(
            instanceId,
            byUid.Values
                .OrderBy(component => component.Order)
                .ThenBy(component => component.Uid, StringComparer.Ordinal)
                .ToArray(),
            ct).ConfigureAwait(false);
    }

    /// <summary>Refuses an import whose pack targets a different Minecraft release or loader than the
    /// instance it would land in. The check runs before any pending revision or override is recorded,
    /// so a mismatched pack leaves the instance's active generation, provenance and files untouched.
    /// A vanilla pack only fits a vanilla instance and vice versa, because the loader is part of the
    /// identity the instance pins.</summary>
    private static void EnsureCompatible(InspectedPack pack, MinecraftInstance instance)
    {
        var minecraft = pack.ComponentRoots
            .FirstOrDefault(root => root.Uid == WellKnownUids.Minecraft);
        if (minecraft is null)
            throw new PackCompatibilityException(
                $"Pack '{pack.Name}' {pack.Version} declares no Minecraft version, so it cannot be "
                + $"imported into instance '{instance.Id}', which pins Minecraft {instance.GameVersion}.");

        if (!string.Equals(minecraft.Version, instance.GameVersion, StringComparison.Ordinal))
            throw new PackCompatibilityException(
                $"Pack '{pack.Name}' {pack.Version} targets Minecraft {minecraft.Version}, but "
                + $"instance '{instance.Id}' pins Minecraft {instance.GameVersion}. Re-import with a "
                + "pack built for the instance's version, or create a new instance from this pack by "
                + "omitting --instance.");

        // A Prism export also pins non-loader components (LWJGL, a patch uid). Those are recorded
        // on the instance after the compatibility gate; only a real loader root participates in
        // the loader decision, so a pin is never mistaken for a second loader.
        var packLoaders = pack.ComponentRoots
            .Where(root => IsLoaderUid(root.Uid))
            .ToArray();
        var matches = packLoaders.Length switch
        {
            0 => instance.Loader is null,
            1 when instance.Loader is { } pinned => string.Equals(
                packLoaders[0].Uid, pinned.Uid, StringComparison.Ordinal)
                && string.Equals(packLoaders[0].Version, pinned.Version, StringComparison.Ordinal),
            _ => false,
        };
        if (!matches)
            throw new PackCompatibilityException(
                $"Pack '{pack.Name}' {pack.Version} targets {DescribeLoader(packLoaders)} but "
                + $"instance '{instance.Id}' is {DescribeLoader(instance.Loader)}. Re-import with a "
                + "pack built for the instance's loader and version, or create a new instance from "
                + "this pack by omitting --instance.");
    }

    private static bool IsLoaderUid(string uid) => uid is
        WellKnownUids.Fabric or WellKnownUids.Quilt or WellKnownUids.Forge
        or WellKnownUids.NeoForge or WellKnownUids.LiteLoader;

    private async Task RollbackCreatedAsync(string instanceId, CancellationToken ct)
    {
        try
        {
            if (_rollbackCreatedInstance is not null)
            {
                await _rollbackCreatedInstance(instanceId, ct).ConfigureAwait(false);
                return;
            }
            var instance = await instances.GetAsync(instanceId, ct).ConfigureAwait(false);
            await instances.DeleteAsync(instanceId, ct).ConfigureAwait(false);
            icons?.Remove(instanceId);
            if (instance is null)
                return;
            if (deployment is not null)
            {
                try
                {
                    await deployment.ForgetAsync(instance, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }
            if (workspace is not null)
            {
                try
                {
                    await InstanceStorageDeletion.DeleteAsync(workspace, instance, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
    }

    private sealed class PackInstallTracker
    {
        public string? CreatedInstanceId { get; private set; }

        public void MarkCreated(string instanceId) => CreatedInstanceId = instanceId;
    }

    private static string DescribeLoader(MinecraftLoader? loader) => loader is null
        ? "vanilla"
        : $"{loader.Uid} {loader.Version}";

    private static string DescribeLoader(IReadOnlyList<PackComponentRoot> loaders) =>
        loaders.Count switch
        {
            0 => "vanilla",
            1 => $"{loaders[0].Uid} {loaders[0].Version}",
            _ => string.Join(" + ", loaders.Select(root => $"{root.Uid} {root.Version}")),
        };
}

/// <summary>The typed Modrinth search result. It stays module-internal because its rows are the
/// ecosystem's provider-neutral model; a surface reads the same values from the flat fields and the
/// serialized payload.</summary>
internal sealed record MinecraftPackSearchView(IReadOnlyList<ModpackSearchHit> Hits);
