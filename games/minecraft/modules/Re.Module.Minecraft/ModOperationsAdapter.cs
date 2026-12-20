using Re.Abi;
using Re.Application;
using Re.Application.Execution;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>The typed result of applying one mod desired-state operation.</summary>
public sealed record MinecraftModApplyView(
    string Instance,
    string Operation,
    long Revision,
    string Generation,
    int Mods,
    int Applied);

/// <summary>Instance-aware mod desired-state operations backed by one Minecraft plugin. Search is
/// always available; every command is registered from its attribute, while a write refuses at
/// execution time when this build wired no reconciliation workflow, because every mod change records
/// a pending desired revision and then materializes it as governed kernel fetches — never a
/// direct-FS install.</summary>
internal sealed class ModProductPlugin(
    MinecraftPlugin minecraft,
    IReconciliationWorkflow? reconciliation = null,
    IProgress<OperationProgress>? progress = null,
    MinecraftContentDeployment? deployment = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.mod");
    private IStore? _store;
    private IJobs? _jobs;
    private ModOperationsAdapter? _operations;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IModOperations>(_ => Operations);
        builder.Export<Re.Module.Minecraft.IInstanceListing>(_ =>
            new MinecraftInstanceListing(new MinecraftInstanceRegistry(Store())));
        builder.Export<Re.Module.Minecraft.IInstalledModListing>(_ =>
            new MinecraftInstalledModListing(minecraft.CreateModRegistry(Store())));

        // The assembly scan registers every attributed mod command exactly once. The adapter still
        // refuses a write at execution time when this build wired no reconciliation workflow.
        builder.AddCommandsFromAssembly(
            typeof(ModProductPlugin).Assembly, typeof(IModOperations));
    }

    /// <summary>The same adapter the plugin exports, so the game's content apply can delegate to the
    /// one install path instead of maintaining a second reconciliation implementation.</summary>
    internal ModOperationsAdapter Operations => _operations ??= new ModOperationsAdapter(
        minecraft.CreateModSearch(Store()),
        new MinecraftInstanceRegistry(Store()),
        reconciliation is null ? null : minecraft.CreateModRegistry(Store()),
        reconciliation,
        reconciliation is null || _jobs is null
            ? null
            : new ReconciliationOperationWorkflow(
                new OperationOrchestrator(_jobs, progress: progress), reconciliation),
        deployment: deployment);

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        _jobs = context.Jobs;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The product mod store is not active.");
}

/// <summary>Adapts instance-aware discovery and durable mod desired state to product command
/// results. A write resolves a pending revision, applies the reconciliation that fetches the exact
/// files and projects the immutable generation, and only on a full success promotes that exact
/// pending generation to active — a refused or partial apply leaves it pending, so a launch never
/// trusts an unmaterialized mods directory.</summary>
internal sealed class ModOperationsAdapter(
    InstanceModSearchService search,
    MinecraftInstanceRegistry instances,
    MinecraftModRegistry? mods = null,
    IReconciliationWorkflow? reconciliation = null,
    ReconciliationOperationWorkflow? operations = null,
    MinecraftContentDeployment? deployment = null) : IModOperations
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
                ("mod.search", ModSearchInput value) => await SearchAsync(value, ct),
                ("mod.list", ModListInput value) => await ListAsync(value, ct),
                ("mod.add", ModAddInput value) => await AddAsync(value, ct),
                ("mod.remove", ModRemoveInput value) => await RemoveAsync(value, ct),
                ("mod.enable", ModEnableProductInput value) => await EnableAsync(value, ct),
                ("mod.disable", ModDisableInput value) => await DisableAsync(value, ct),
                ("mod.update", ModUpdateInput value) => await UpdateAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Mod operation '{operation}' is not available in this build."),
            };
        }
        catch (ModSearchUnsupportedException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "mod.search.unsupported"),
                new ResultField("Error", exception.Message),
            ])
            {
                Error = new ProductError("mod.search.unsupported", exception.Message),
            };
        }
        catch (ModResolutionException exception)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "mod.resolution"),
                new ResultField("Error", exception.Message),
            ])
            {
                Error = new ProductError("mod.resolution", exception.Message),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> SearchAsync(
        ModSearchInput input,
        CancellationToken ct)
    {
        var instance = await InstanceIdAsync(input.Instance, ct);
        var hits = await search.SearchAsync(instance, input.Query, ct).ConfigureAwait(false);
        var payload = new LauncherModSearchResult(
            instance,
            input.Query,
            hits.Select(hit => new LauncherModHit(
                hit.Provider, hit.ProjectId, hit.Title, hit.Summary)).ToArray());
        if (hits.Count == 0)
            return new ProductCommandResult(
                true, [new ResultField("Mods", "none")], payload);

        var fields = hits.Select(hit => new ResultField(
            hit.Title,
            $"{hit.Provider}:{hit.ProjectId}"
            + (string.IsNullOrWhiteSpace(hit.Summary) ? string.Empty : $" — {hit.Summary}")))
            .ToArray();
        var view = ProductPresentation.Table(
            $"Mods matching \"{input.Query}\"",
            ["Mod", "Id", "Summary"],
            hits.Select(hit => new[]
            {
                ProductPresentation.Cell(hit.Title, Emphasis.Accent),
                ProductPresentation.Cell($"{hit.Provider}:{hit.ProjectId}", Emphasis.Muted),
                ProductPresentation.Cell(
                    string.IsNullOrWhiteSpace(hit.Summary) ? null : hit.Summary),
            }));
        return new RichProductResult(true, fields, view, payload);
    }

    private async Task<ProductCommandResult> ListAsync(ModListInput input, CancellationToken ct)
    {
        var registry = Registry();
        var roots = await registry.ListAsync(input.Instance, ct).ConfigureAwait(false);
        var state = await registry.GetAsync(input.Instance, ct).ConfigureAwait(false);
        var installed = InstalledArtifacts(state);
        string? Version(RequestedModRoot root) =>
            installed.TryGetValue((root.Provider, root.ProjectId), out var artifact)
                ? artifact.Version
                : null;
        var payload = new LauncherModList(
            input.Instance,
            roots.Select(root => new LauncherModView(
                root.Provider, root.ProjectId, root.Enabled, Version(root))).ToArray());
        if (roots.Count == 0)
            return new ProductCommandResult(
                true, [new ResultField("Mods", "none")], payload);

        var fields = roots.Select(root => new ResultField(
            $"{root.Provider}:{root.ProjectId}",
            (root.Enabled ? "enabled" : "disabled") + $"; version {Version(root)}")).ToArray();
        // The Mod column carries the whole provider:project selector — the exact string a person
        // pastes back into mod add/remove/enable — rather than splitting it across two columns. The
        // version column comes from the active generation (falling back to a pending one), so the
        // listing names the file that actually launches, not only the requested root.
        var view = ProductPresentation.Table(
            "Installed mods",
            [" ", "Mod", "Version", "State"],
            roots.Select(root => new[]
            {
                root.Enabled
                    ? ProductPresentation.Cell("\u25cf", Emphasis.Positive)
                    : ProductPresentation.Cell("\u00b7", Emphasis.Muted),
                ProductPresentation.Cell($"{root.Provider}:{root.ProjectId}", Emphasis.Accent),
                ProductPresentation.Cell(Version(root) ?? "not applied", Emphasis.Muted),
                root.Enabled
                    ? ProductPresentation.Cell("enabled", Emphasis.Positive)
                    : ProductPresentation.Cell("disabled", Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view, payload);
    }

    private static IReadOnlyDictionary<(string Provider, string ProjectId), ModArtifact>
        InstalledArtifacts(MinecraftModDesiredState state)
    {
        var result = new Dictionary<(string, string), ModArtifact>();
        foreach (var pin in state.Active?.Mods ?? [])
            result[(pin.Artifact.Provider, pin.Artifact.ProjectId)] = pin.Artifact;
        foreach (var pin in state.Pending?.Mods ?? [])
            result.TryAdd((pin.Artifact.Provider, pin.Artifact.ProjectId), pin.Artifact);
        return result;
    }

    private Task<ProductCommandResult> AddAsync(ModAddInput input, CancellationToken ct)
    {
        var (provider, projectId) = Selector(input.Mod);
        return ApplyAsync(
            "add", input.Instance,
            (registry, token) => registry.AddAsync(
                input.Instance, provider, projectId, input.Version, token),
            input.Background,
            input.AllowSources,
            ct);
    }

    private Task<ProductCommandResult> RemoveAsync(ModRemoveInput input, CancellationToken ct)
    {
        var (provider, projectId) = Selector(input.Mod);
        return ApplyAsync(
            "remove", input.Instance,
            (registry, token) => registry.RemoveAsync(input.Instance, provider, projectId, token),
            input.Background,
            input.AllowSources,
            ct,
            localError: NotRequested(input.Instance, provider, projectId, ct));
    }

    private Task<ProductCommandResult> EnableAsync(
        ModEnableProductInput input, CancellationToken ct)
    {
        var (provider, projectId) = Selector(input.Mod);
        return ApplyAsync(
            "enable", input.Instance,
            (registry, token) => registry.EnableAsync(input.Instance, provider, projectId, token),
            input.Background,
            input.AllowSources,
            ct,
            localError: NotRequested(input.Instance, provider, projectId, ct));
    }

    private Task<ProductCommandResult> DisableAsync(ModDisableInput input, CancellationToken ct)
    {
        var (provider, projectId) = Selector(input.Mod);
        return ApplyAsync(
            "disable", input.Instance,
            (registry, token) => registry.DisableAsync(input.Instance, provider, projectId, token),
            input.Background,
            input.AllowSources,
            ct,
            localError: NotRequested(input.Instance, provider, projectId, ct));
    }

    private Task<ProductCommandResult> UpdateAsync(ModUpdateInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Mod))
            return ApplyAsync(
                "update", input.Instance,
                (registry, token) => registry.UpdateAllAsync(input.Instance, token),
                input.Background,
                input.AllowSources,
                ct,
                localError: NoRequestedMods(input.Instance, ct));
        var (provider, projectId) = Selector(input.Mod);
        return ApplyAsync(
            "update", input.Instance,
            (registry, token) => registry.UpdateAsync(input.Instance, provider, projectId, token),
            input.Background,
            input.AllowSources,
            ct,
            localError: NotRequested(input.Instance, provider, projectId, ct));
    }

    /// <summary>Records a pending mod revision, applies it through reconciliation, and confirms the
    /// exact revision and generation active on a full success. A refused or partial apply leaves the
    /// pending state untouched and reports which steps did not land.</summary>
    private async Task<ProductCommandResult> ApplyAsync(
        string operation,
        string instance,
        Func<MinecraftModRegistry, CancellationToken, Task<PendingModRevision>> change,
        bool background,
        string? allowSources,
        CancellationToken ct,
        Func<Task<string?>>? localError = null,
        bool materialize = true)
    {
        var registry = Registry();
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                $"Mod {operation} is not available in this build.");

        // A mod write resolves provider metadata and fetches files over the network. Refuse before
        // resolving anything, so an uninstalled instance neither fetches nor records a pending
        // revision without the caller's source consent. An input that names state this instance
        // does not have still gets its specific local refusal rather than a consent wall.
        if (!SourceConsent.GrantsAny(allowSources))
        {
            if (localError is not null
                && await localError().ConfigureAwait(false) is { } local)
                return ProductCommandResult.Failure(local);
            const string sourcesMessage =
                "Mod changes resolve provider metadata and download files over the network; "
                + "re-run with --allow-sources all (or the provider host prefixes) to permit it.";
            return new ProductCommandResult(false,
            [
                new ResultField("Error code", "minecraft.sources"),
                new ResultField("Error", sourcesMessage),
            ])
            {
                Error = new ProductError("minecraft.sources", sourcesMessage),
            };
        }

        // For a background request, refuse before recording anything so a pending revision never
        // lingers unapplied without a foreground apply path.
        if (background)
        {
            return ProductCommandResult.Failed(new ProductError(
                "minecraft.background-unavailable",
                "Background operations are not available in this build."));
        }

        var pending = await change(registry, ct).ConfigureAwait(false);

        // An instance whose install never sealed has no generated files to project yet: the desired
        // revision is the whole effect, and the first install converges to it. Only a materialized
        // instance needs the reconciliation apply.
        if (!materialize)
        {
            var confirmed = await registry.ConfirmAppliedAsync(
                instance, pending.Lock.Revision, pending.Recipe.Generation, ct).ConfigureAwait(false);
            return new ProductCommandResult(true,
            [
                new ResultField("Instance", instance),
                new ResultField("Operation", $"mod {operation}"),
                new ResultField("Revision", confirmed.Revision.ToString()),
                new ResultField("Generation", pending.Recipe.Generation),
                new ResultField("Mods", pending.Lock.Mods.Count.ToString()),
            ],
            new MinecraftModApplyView(
                instance,
                operation,
                confirmed.Revision,
                pending.Recipe.Generation,
                pending.Lock.Mods.Count,
                Applied: 0));
        }

        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            SourceConsent.Parse(allowSources),
            []);
        // A mod change materializes the whole instance generation — a first add on an uninstalled
        // instance is a full game install. Route it through the operation workflow so its download
        // progress, speed and ETA draw live on stderr, exactly as instance install does; fall back to
        // the plain workflow only in a build that wired no jobs service to carry the operation.
        ReconciliationApplyResult applied;
        if (operations is not null)
        {
            var outcome = await operations.InstallAsync(
                $"mod:{operation}:{instance}", request, ct).ConfigureAwait(false);
            if (outcome.Value is not { } value)
            {
                var message = $"The mod {operation} operation did not complete ({outcome.Status}).";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance),
                    new ResultField("Operation", $"mod {operation}"),
                    new ResultField("Status", outcome.Status.ToString()),
                ])
                {
                    Error = new ProductError("minecraft.operation-failed", message),
                };
            }
            applied = value;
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
                ? $"The mod {operation} operation did not complete ({applied.Status})."
                : $"The mod {operation} operation failed: {failed}";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance),
                new ResultField("Operation", $"mod {operation}"),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", failed),
            ])
            {
                Error = new ProductError("minecraft.mod-apply-failed", message),
            };
        }

        // The Forge-family `mods/` directory is engine-owned: once reconciliation has fetched the
        // exact generation, the deployment places it and removes jars the previous generation owned.
        // A deployment failure is not a confirmed revision, so the pending revision stays pending.
        if (deployment is not null)
        {
            try
            {
                var plan = await deployment.PlanAsync(
                        instance, ContentDeploymentMethods.Copy, ct)
                    .ConfigureAwait(false);
                var deployed = await deployment.ApplyAsync(
                    new ContentDeploymentRequest(
                        instance,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: plan.PlanHash),
                    progress: null,
                    ct).ConfigureAwait(false);
                if (!deployed.Applied)
                {
                    const string message = "The mods directory deployment did not apply.";
                    return new ProductCommandResult(false,
                    [
                        new ResultField("Error code", "minecraft.deployment"),
                        new ResultField("Error", message),
                        new ResultField("Instance", instance),
                        new ResultField("Operation", $"mod {operation}"),
                        new ResultField("Generation", pending.Recipe.Generation),
                    ])
                    {
                        Error = new ProductError("minecraft.deployment", message),
                    };
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new ProductCommandResult(false,
                [
                    new ResultField("Error code", "minecraft.deployment"),
                    new ResultField("Error", exception.Message),
                    new ResultField("Instance", instance),
                    new ResultField("Operation", $"mod {operation}"),
                    new ResultField("Generation", pending.Recipe.Generation),
                ])
                {
                    Error = new ProductError("minecraft.deployment", exception.Message),
                };
            }
        }

        var active = await registry.ConfirmAppliedAsync(
            instance, pending.Lock.Revision, pending.Recipe.Generation, ct).ConfigureAwait(false);
        return new ProductCommandResult(true,
        [
            new ResultField("Instance", instance),
            new ResultField("Operation", $"mod {operation}"),
            new ResultField("Revision", active.Revision.ToString()),
            new ResultField("Generation", pending.Recipe.Generation),
            new ResultField("Mods", pending.Lock.Mods.Count.ToString()),
            new ResultField("Applied", applied.Applied.ToString()),
        ],
        new MinecraftModApplyView(
            instance,
            operation,
            active.Revision,
            pending.Recipe.Generation,
            pending.Lock.Mods.Count,
            applied.Applied));
    }

    /// <summary>True when this build can materialize a mod generation; a content apply delegates
    /// here and must refuse with a stable code when it is false.</summary>
    internal bool CanApply => reconciliation is not null;

    /// <summary>Records every requested root in one pending revision and applies it once through the
    /// same reconciliation-and-confirm flow a <c>mod add</c> uses. The content capability calls this
    /// instead of opening a second mutation path.</summary>
    internal Task<ProductCommandResult> ApplySelectionsAsync(
        string instance,
        IReadOnlyList<RequestedModRoot> roots,
        CancellationToken ct) =>
        ApplyAsync(
            "add",
            instance,
            async (registry, token) =>
            {
                PendingModRevision? pending = null;
                foreach (var root in roots)
                {
                    pending = await registry.AddAsync(
                        instance, root.Provider, root.ProjectId, root.PinnedFileId, token)
                        .ConfigureAwait(false);
                    if (!root.Enabled)
                    {
                        pending = await registry.DisableAsync(
                            instance, root.Provider, root.ProjectId, token).ConfigureAwait(false);
                    }
                }

                return pending ?? throw new InvalidOperationException(
                    "A content apply needs at least one package selection.");
            },
            background: false,
            // The platform content workflow already obtained its own source consent before it
            // reached this capability; there is no CLI flag to re-read here.
            allowSources: "all",
            ct);

    /// <summary>Enables or disables the named requested roots through the same desired-revision and
    /// reconciliation workflow a <c>mod enable</c> or <c>mod disable</c> uses. An instance whose
    /// install never sealed has nothing to project, so the revision is confirmed without a
    /// materializing apply and the first install converges to it.</summary>
    internal async Task<ProductCommandResult> SetEnabledAsync(
        string instance,
        IReadOnlyList<string> entryIds,
        bool enabled,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entryIds);
        if (entryIds.Count == 0)
        {
            return ProductCommandResult.Failure(
                "Select at least one provider:project entry id from the profile.");
        }

        var selectors = entryIds.Select(Selector).ToArray();
        var subject = await instances.GetAsync(instance, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(instance);
        return await ApplyAsync(
            enabled ? "enable" : "disable",
            instance,
            async (registry, token) =>
            {
                PendingModRevision? pending = null;
                foreach (var (provider, projectId) in selectors)
                {
                    pending = enabled
                        ? await registry.EnableAsync(instance, provider, projectId, token)
                            .ConfigureAwait(false)
                        : await registry.DisableAsync(instance, provider, projectId, token)
                            .ConfigureAwait(false);
                }

                return pending ?? throw new InvalidOperationException(
                    "A mod edit needs at least one entry id.");
            },
            background: false,
            // The platform content workflow already obtained its own source consent before it
            // reached this capability; there is no CLI flag to re-read here.
            allowSources: "all",
            ct,
            materialize: subject.Install.ActiveSeal is not null).ConfigureAwait(false);
    }

    /// <summary>The specific refusal an enable/disable/remove/update names when the instance does
    /// not request that root. It is checked before the consent wall so a missing mod reads as
    /// missing even when the caller passed no sources.</summary>
    private Func<Task<string?>> NotRequested(
        string instance,
        string provider,
        string projectId,
        CancellationToken ct) =>
        async () =>
        {
            var state = await Registry().GetAsync(instance, ct).ConfigureAwait(false);
            return state.Requested.Any(root => root.Provider == provider
                && root.ProjectId == projectId)
                ? null
                : $"Mod '{provider}:{projectId}' is not requested.";
        };

    /// <summary>The update-all refusal when the instance requests nothing, checked before the
    /// consent wall for the same reason.</summary>
    private Func<Task<string?>> NoRequestedMods(string instance, CancellationToken ct) =>
        async () => (await Registry().GetAsync(instance, ct).ConfigureAwait(false))
            .Requested.Count == 0
            ? "No mods are requested; nothing to update."
            : null;

    private MinecraftModRegistry Registry() => mods
        ?? throw new InvalidOperationException(
            "Mod management is not available in this build.");

    /// <summary>Splits a <c>provider:project</c> selector, defaulting the provider to Modrinth when
    /// only a bare project id is given.</summary>
    private static (string Provider, string ProjectId) Selector(string mod)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mod);
        var colon = mod.IndexOf(':', StringComparison.Ordinal);
        return colon < 0
            ? ("modrinth", mod.Trim())
            : (mod[..colon].Trim(), mod[(colon + 1)..].Trim());
    }

    private async Task<string> InstanceIdAsync(string? requested, CancellationToken ct) =>
        requested ?? (await instances.SelectedAsync(ct))?.Id
        ?? throw new InvalidOperationException(
            "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");
}
