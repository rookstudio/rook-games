using Re.Abi;
using Re.Application;
using Re.Application.Execution;
using Re.Application.Operations;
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
    ReconciliationWorkflow? reconciliation = null,
    KernelWorkspace? workspace = null,
    IProgress<OperationProgress>? progress = null,
    InstanceIconStore? icons = null,
    DaemonGateway? daemon = null,
    bool machineReadable = false,
    ModrinthPackBrowser? browser = null,
    string? browserCache = null,
    MinecraftContentDeployment? deployment = null) : IPlugin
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
            daemon,
            machineReadable,
            progress,
            browser,
            browserCache,
            deployment));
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
    private static Func<string, bool>? InstanceFileProbe(KernelWorkspace? workspace) =>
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
    ReconciliationWorkflow? reconciliation = null,
    KernelWorkspace? workspace = null,
    Re.Eco.Minecraft.Packs.CurseForge.ICurseForgePackResolver? curseForge = null,
    Re.Eco.Minecraft.Mods.MinecraftModRegistry? mods = null,
    ReconciliationOperationWorkflow? operations = null,
    InstanceIconStore? icons = null,
    DaemonGateway? daemon = null,
    bool machineReadable = false,
    IProgress<OperationProgress>? progress = null,
    ModrinthPackBrowser? browser = null,
    string? browserCache = null,
    MinecraftContentDeployment? deployment = null) : IPackOperations
{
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
                _ => ProductCommandResult.Failure(
                    $"Pack operation '{operation}' is not available in this build."),
            };
        }
        catch (PackResolutionException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.resolution"),
                new ResultField("Error", exception.Message),
            ]);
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
        var pack = await InspectPackAsync(Path.GetFullPath(input.File), input.AllowSources, ct);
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
        if (!HasSourceConsent(input.AllowSources))
            return ProductCommandResult.Failure(
                "Searching Modrinth reads its catalogue over the network; re-run with "
                + "--allow-sources all (or the Modrinth API host prefix) to permit it.");
        if (browser is null)
            return ProductCommandResult.Failure("Modpack search is not available in this build.");

        var hits = await browser.SearchAsync(
            input.Query,
            input.Limit ?? 20,
            input.Minecraft,
            LoaderTag(input.Loader),
            ct).ConfigureAwait(false);
        if (hits.Count == 0)
            return ProductCommandResult.Success("Modpacks", "none")
                with { Payload = new MinecraftPackSearchView([]) };

        var fields = hits.Select(hit => new ResultField(
            hit.ProjectId,
            $"{hit.Title} by {hit.Author ?? "unknown"} — {hit.Downloads} downloads"
            + (hit.Summary is null ? string.Empty : $"; {hit.Summary}"))).ToArray();
        var view = ProductPresentation.Table(
            "Modrinth modpacks",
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

    /// <summary>Resolves a Modrinth modpack, downloads its exact mrpack file, and hands it to the
    /// same import path a local archive uses. The archive remains in the pack cache, so a retry or a
    /// second install does not re-download it.</summary>
    private async Task<ProductCommandResult> InstallAsync(
        PackInstallInput input,
        CancellationToken ct)
    {
        if (!HasSourceConsent(input.AllowSources))
            return ProductCommandResult.Failure(
                "Installing a Modrinth modpack reads its catalogue and downloads its archive; re-run "
                + "with --allow-sources all (or the Modrinth host prefixes) to permit it.");
        if (browser is null || browserCache is null)
            return ProductCommandResult.Failure("Modpack installation is not available in this build.");
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                "Modpack installation needs the reconciliation workflow, which this build did not "
                + "wire; use 'pack inspect' and 'pack import' instead.");

        var version = await browser.ResolveAsync(
            input.Project,
            input.Version,
            input.Minecraft,
            LoaderTag(input.Loader),
            ct).ConfigureAwait(false);
        var archive = await browser.DownloadAsync(version, browserCache, ct).ConfigureAwait(false);
        var imported = await ImportAsync(
            new PackImportInput(
                archive,
                input.Instance,
                "all",
                input.Replace,
                input.AllowUserData,
                input.Background),
            ct).ConfigureAwait(false);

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

    /// <summary>Inspects the archive, records a pending pack revision, stages its overrides from the
    /// archive, applies its downloads through reconciliation, and confirms the exact revision and
    /// generation active on a full success. Overrides stage first so their bytes are in the content
    /// store before the install plan names them; a generation is promoted active only once both its
    /// overrides and its downloads landed, so a failure at either step leaves it pending.</summary>
    private async Task<ProductCommandResult> ImportAsync(
        PackImportInput input,
        CancellationToken ct)
    {
        var registry = Registry();
        if (reconciliation is null)
            return ProductCommandResult.Failure("Pack import is not available in this build.");

        // Refuse a background submit up front, before the import records a pending revision and stages
        // overrides into the content store that would otherwise linger unapplied without a daemon.
        if (input.Background
            && await DaemonBackground.UnavailableAsync(daemon, ct).ConfigureAwait(false)
                is { } unavailable)
            return unavailable;

        var archivePath = Path.GetFullPath(input.File);
        var pack = await InspectPackAsync(archivePath, input.AllowSources, ct);
        var instance = await ImportTargetAsync(input.Instance, pack, ct);

        // Adopt the modpack's own bundled icon for the instance's terminal preview, overwriting any
        // prior one. Best-effort and only when an icon store is wired (never under --json); a pack
        // with no bundled icon keeps its procedural fallback.
        icons?.ExtractFromArchive(instance, archivePath);

        var options = new PackImportOptions(input.AllowUserData, input.Replace);
        var pending = await registry.ImportAsync(instance, pack, options, ct).ConfigureAwait(false);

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
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", "pack import"),
                    new ResultField("Status", staged.Status.ToString()),
                    new ResultField("Stage", "overrides"),
                    new ResultField("Failed", staged.Failed.Count == 0
                        ? "none"
                        : string.Join("; ", staged.Failed.Select(failure =>
                            $"{failure.Step.Value}: {failure.Code}"))),
                ]);
        }

        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            ReconciliationSourceConsent.All,
            []);
        // The overrides now live in the content store and the pending revision is durable, so a
        // background submit hands the download-heavy reconcile and the confirm to the daemon: it
        // re-materializes those overrides from the store and promotes this exact revision on success.
        if (input.Background)
        {
            var submit = new DaemonRequest(
                DaemonProtocol.Submit,
                Kind: "pack",
                Target: instance,
                // The inline path reconciles an import with full source consent; carry the same across
                // the socket so the daemon's declared-download fetches are not refused.
                AllowSources: "all",
                Revision: pending.State.Revision,
                Generation: pending.Recipe.Generation);
            return await DaemonBackground.SubmitAsync(daemon!, machineReadable, submit, ct, progress)
                .ConfigureAwait(false);
        }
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
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", "pack import"),
                    new ResultField("Status", outcome.Status.ToString()),
                ]);
            applied = value;
            operationId = outcome.OperationId;
        }
        else
        {
            applied = await reconciliation.InstallAsync(request, ct).ConfigureAwait(false);
        }
        if (!applied.Succeeded)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance),
                new ResultField("Operation", "pack import"),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", applied.Failed.Count == 0
                    ? "none"
                    : string.Join("; ", applied.Failed.Select(failure =>
                        $"{failure.Step.Value}: {failure.Code}"))),
            ]);
        }

        if (deployment is not null)
        {
            try
            {
                await deployment.ApplyAsync(
                    new ContentDeploymentRequest(
                        instance,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy),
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
                ]);
            }
        }
        var active = await registry.ConfirmAppliedAsync(
            instance, pending.State.Revision, pending.Recipe.Generation, ct).ConfigureAwait(false);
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
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.instance"),
                new ResultField("Error",
                    $"Minecraft instance '{input.Instance}' does not exist."),
            ]);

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
            ]);
        }

        var path = Path.GetFullPath(input.File);
        if (File.Exists(path) && !input.Replace)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "pack.export.exists"),
                new ResultField("Error",
                    $"'{path}' already exists; choose a new path or pass --replace to overwrite it."),
                new ResultField(
                    "Next",
                    $"rl minecraft pack export {instance.Id} {input.File} --replace"),
            ]);
        }

        // A pack is a file a person may hand to someone else. The confined set writes through a
        // sibling temporary file and renames only after every byte is on disk, so an interrupted
        // export never leaves a truncated archive under the requested name. Confining one level
        // above the requested directory makes a directory swapped for a symbolic link a refusal,
        // while the chosen parent remains the trusted root.
        var directory = Path.GetDirectoryName(path) ?? path;
        var root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(directory))
            ?? directory;
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        using var set = new ConfinedFileSet(root);
        set.Write(relative, bytes, mode: null, replace: input.Replace);
        await set.CommitAsync(ct).ConfigureAwait(false);

        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Operation", "pack export"),
            new ResultField("Format", format),
            new ResultField("File", path),
            new ResultField("Generation", recipe.Generation),
            new ResultField("Downloads", recipe.Downloads.Count.ToString()),
            new ResultField("Overrides", recipe.Overrides.Count.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Exported {instance.Id}", fields),
            new LauncherPackExportView(
                instance.Id,
                path,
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
            && !HasSourceConsent(allowSources))
            throw new PackResolutionException(
                "Inspecting a CurseForge pack reads its files' metadata from the CurseForge API over "
                + "the network; re-run with --allow-sources all (or the metadata host prefixes) to "
                + "permit it.");
        return await PackArchive.InspectAsync(archivePath, curseForge, ct).ConfigureAwait(false);
    }

    // "all", or at least one named prefix. Empty or whitespace is no consent. Mirrors the parse
    // every other consenting product command uses so the flag reads the same everywhere.
    private static bool HasSourceConsent(string? allowSources) =>
        (allowSources ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Length > 0;

    private MinecraftPackRegistry Registry() => packs
        ?? throw new InvalidOperationException(
            "Pack management is not available in this build.");

    /// <summary>Resolves the instance an import lands in. An explicit <c>--instance</c> that already
    /// exists, or the selected instance when none is named, is imported into as-is. An explicit
    /// <c>--instance</c> that does not exist yet is created from the pack's declared game and loader,
    /// so importing a downloaded pack yields a playable instance without a separate <c>instance
    /// create</c>; the created instance becomes the selected one when nothing else is. Omitting
    /// <c>--instance</c> with nothing selected stays refused, since there is no name to give a new
    /// instance.</summary>
    private async Task<string> ImportTargetAsync(
        string? requested, InspectedPack pack, CancellationToken ct)
    {
        var existing = requested is null
            ? await instances.SelectedAsync(ct).ConfigureAwait(false)
            : await instances.GetAsync(requested, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing.Id;
        if (requested is null)
            throw new InvalidOperationException(
                "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");

        var minecraft = pack.ComponentRoots.FirstOrDefault(root => root.Uid == WellKnownUids.Minecraft)
            ?? throw new InvalidOperationException(
                $"Pack '{pack.Name}' declares no Minecraft version, so instance '{requested}' "
                + "cannot be created from it.");
        var loaderRoot = pack.ComponentRoots.FirstOrDefault(root => root.Uid != WellKnownUids.Minecraft);
        var created = await instances.CreateAsync(new CreateMinecraftInstance(
            MinecraftInstanceRules.Canonicalize(requested, "instance"),
            requested,
            minecraft.Version,
            loaderRoot is null ? null : new MinecraftLoader(loaderRoot.Uid, loaderRoot.Version)), ct)
            .ConfigureAwait(false);
        if (await instances.SelectedAsync(ct).ConfigureAwait(false) is null)
            await instances.SelectAsync(created.Id, ct).ConfigureAwait(false);
        return created.Id;
    }
}

/// <summary>The typed Modrinth search result. It stays module-internal because its rows are the
/// ecosystem's provider-neutral model; a surface reads the same values from the flat fields and the
/// serialized payload.</summary>
internal sealed record MinecraftPackSearchView(IReadOnlyList<ModpackSearchHit> Hits);
