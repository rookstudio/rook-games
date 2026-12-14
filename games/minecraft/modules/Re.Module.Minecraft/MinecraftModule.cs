using System.Net.Http;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Packs;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Minecraft;

/// <summary>Minecraft's product module: its ecosystem plugin, instances, Java, mods, packs,
/// snapshots, content-store maintenance, doctor probes and daemon submit handling. Accounts are
/// consumed through the shared broker and are owned by the account modules, not by this game.</summary>
public sealed class MinecraftModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "minecraft";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups =>
    [
        new("minecraft", "Unofficial Minecraft: Java Edition module; set up, install and play, manage instances, mods and runtimes", 20),
    ];

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var jobs = services.Require<IJobs>();
        var workspace = services.Require<KernelWorkspace>();
        var reconciliation = services.Require<ReconciliationWorkflow>();
        var launch = services.Require<LaunchWorkflow>();
        var daemon = services.Require<DaemonGateway>();
        var http = services.Require<HttpClient>();
        var options = services.Require<ModuleOptions>();
        // Platform save snapshots are durable references the ecosystem cannot enumerate itself.
        // Older hosts do not publish the seam; collection then keeps its instance-only reachability.
        var contentReferences = services.Find<IContentReferences>();

        var accounts = services.Require<IAccountDirectory>();
        var accountSessions = services.Require<IAccountSessionBroker>();
        var metadataCache = Path.Combine(paths.Cache, "eco.minecraft", "meta");
        var minecraft = new MinecraftPlugin(
            http,
            metadata: null,
            metadataCache: metadataCache,
            curseForgeApiKey: options.Setting("RELIB_CURSEFORGE_API_KEY"),
            worldRoot: workspace.World);
        var icons = options.MachineReadable
            ? null
            : new InstanceIconStore(Path.Combine(paths.Cache, "instances", "icons"));
        var packBrowser = new Re.Eco.Minecraft.Packs.ModrinthPackBrowser(http);
        var packCache = Path.Combine(paths.Cache, "eco.minecraft", "packs");

        builder.AddPlugin(MinecraftPlugin.Id, minecraft);
        builder.AddPlugin(VersionProductPlugin.Id, new VersionProductPlugin(minecraft));
        builder.AddPlugin(StatusProductPlugin.Id, new StatusProductPlugin(accounts, paths.Data));
        var saves = new MinecraftSaveGame(minecraft, workspace);
        var deployment = new MinecraftContentDeployment(
            () => minecraft.ActiveStore,
            workspace,
            Path.Combine(paths.Data, "minecraft", "deployment"));
        var packLifecycle = new MinecraftPackLifecycle(
            () => minecraft.ActiveStore,
            minecraft,
            workspace,
            reconciliation,
            deployment,
            packBrowser,
            packCache,
            icons);
        var mods = new ModProductPlugin(
            minecraft, reconciliation, options.Progress, daemon, options.MachineReadable,
            deployment);
        var content = new MinecraftContentGame(minecraft, mods);
        var diagnostics = new MinecraftDiagnosticGame(minecraft, workspace);
        var captures = new MinecraftCaptureSource(minecraft, workspace);
        var updates = new MinecraftContentUpdateGame(minecraft, () => minecraft.ActiveStore, reconciliation);
        var installer = new MinecraftContentInstaller(
            () => minecraft.ActiveStore,
            deployment,
            Path.Combine(paths.Data, "minecraft", "install"));
        var backups = new MinecraftBackupGame(
            () => minecraft.ActiveStore,
            workspace,
            saves,
            options.Setting(MinecraftBackupGame.PrismInstancesSetting),
            http: http);
        async Task DeleteStorage(MinecraftInstance instance, CancellationToken ct)
        {
            await deployment.ForgetAsync(instance, ct).ConfigureAwait(false);
            await InstanceStorageDeletion.DeleteAsync(workspace, instance, ct).ConfigureAwait(false);
        }
        var readiness = new MinecraftReadiness(
            accounts, () => minecraft.ActiveStore, content, saves, diagnostics, captures, updates,
            backups, deployment, installer, DeleteStorage,
            new MinecraftGameVersions(() => minecraft.ActiveStore, minecraft.CreateVersionCatalog),
            accountSessions,
            packLifecycle);
        builder.AddGame(readiness, MinecraftProductPlugin.Id);
        var browsers = services.Find<ServerBrowserRegistry>();
        if (browsers is not null)
        {
            var existingBrowser = browsers.List().FirstOrDefault(browser =>
                string.Equals(browser.GameId, MinecraftPlugin.EcosystemId, StringComparison.Ordinal));
            if (existingBrowser is null)
            {
                var browser = browsers.AddWithOwner(
                    new MinecraftServerBrowser(() => minecraft.ActiveStore, workspace));
                builder.Attach(MinecraftProductPlugin.Id, browser);
            }
            else if (string.Equals(
                         existingBrowser.GetType().FullName,
                         typeof(MinecraftServerBrowser).FullName,
                         StringComparison.Ordinal))
            {
                // A staging load gets its own AssemblyLoadContext, so the already-installed adapter
                // is a different runtime type with the same identity. Compare the stable name and
                // replace this game's own browser during the validation registration.
                browsers.Remove(MinecraftPlugin.EcosystemId);
                var browser = browsers.AddWithOwner(
                    new MinecraftServerBrowser(() => minecraft.ActiveStore, workspace));
                builder.Attach(MinecraftProductPlugin.Id, browser);
            }
            else
            {
                throw new InvalidOperationException(
                    $"A different server browser already claims game '{MinecraftPlugin.EcosystemId}'.");
            }
        }
        var product = new MinecraftProductPlugin(
            accounts,
            accountSessions,
            reconciliation,
            launch,
            java: storeArg => minecraft.JavaRuntimeFacade(storeArg),
            progress: options.Progress,
            icons: icons,
            daemon: daemon,
            machineReadable: options.MachineReadable,
            promptBridge: options.PromptBridge,
            deleteStorage: DeleteStorage,
            versionCatalog: minecraft.CreateVersionCatalog,
            launchGate: services.Find<IGameLaunchGate>(),
            updateGate: services.Find<IContentUpdateGate>(),
            deployment: deployment);
        builder.AddPlugin(MinecraftProductPlugin.Id, product);
        var netplay = services.Require<NetplayGameRegistry>();
        var registered = netplay.Find(MinecraftNetplayGame.Id);
        if (registered is null)
        {
            var netplayRegistration = netplay.RegisterWithOwner(new MinecraftNetplayGame(product));
            builder.Attach(MinecraftProductPlugin.Id, netplayRegistration);
        }
        else if (!string.Equals(
                     registered.GetType().FullName,
                     typeof(MinecraftNetplayGame).FullName,
                     StringComparison.Ordinal))
        {
            // A staging load gets its own AssemblyLoadContext, so the already-installed adapter is
            // a different runtime type with the same identity. Compare the stable name instead.
            throw new InvalidOperationException(
                $"A different netplay adapter already claims game '{MinecraftNetplayGame.Id}'.");
        }
        // A module install stages a replacement in the process that already loaded the installed
        // copy. The registry is process-wide, so re-registering the same adapter during staging is
        // the one duplicate that must be tolerated; the next process loads the replacement alone.
        builder.AddPlugin(ModProductPlugin.Id, mods);
        builder.AddPlugin(
            PackProductPlugin.Id,
            new PackProductPlugin(
                minecraft, reconciliation, workspace, options.Progress, icons, daemon,
                options.MachineReadable,
                packBrowser,
                packCache,
                deployment,
                minecraft.CreateCurseForgePackBrowser(),
                packLifecycle));
        builder.AddPlugin(
            SnapshotProductPlugin.Id,
            new SnapshotProductPlugin(minecraft, saves, workspace));
        builder.AddPlugin(
            StoreProductPlugin.Id,
            new StoreProductPlugin(minecraft, workspace, contentReferences));
        builder.AddPlugin(
            WorldProductPlugin.Id,
            new WorldProductPlugin(workspace, paths.Data));
        builder.AddPlugin(
            DiagnosticProductPlugin.Id,
            new DiagnosticProductPlugin(workspace, daemon, options.MachineReadable));
        builder.AddPlugin(
            CopyProductPlugin.Id,
            new CopyProductPlugin(workspace, icons));
        builder.AddPlugin(
            InstanceArchivePlugin.Id,
            new InstanceArchivePlugin(workspace));
        builder.AddPlugin(
            ContentPackProductPlugin.Id,
            new ContentPackProductPlugin(workspace));
        builder.AddPlugin(
            DefaultsProductPlugin.Id,
            new DefaultsProductPlugin());
        builder.AddPlugin(
            ServerProductPlugin.Id,
            new ServerProductPlugin(workspace));
        builder.AddPlugin(
            ComponentProductPlugin.Id,
            new ComponentProductPlugin(
                () => minecraft.CreateComponentService(minecraft.ActiveStore)));

        builder.AddShareGame(new MinecraftShareGame(
            () => minecraft.ActiveStore, minecraft, workspace, reconciliation, deployment));

        var inventory = new MinecraftInstanceInventoryInspection(() => minecraft.ActiveStore);
        builder.AddDoctorProbe(
            new MetadataCacheDoctorProbe(new MinecraftMetadataCacheInspection(metadataCache)));
        builder.AddDoctorProbe(new InstanceStorageDoctorProbe(inventory));
        builder.AddDoctorProbe(new JavaRuntimeDoctorProbe(inventory));
        builder.AddDoctorProbe(new ContentGenerationDoctorProbe(inventory));

        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> submit =
            (request, ct) => SubmitAsync(
                request, minecraft, () => minecraft.ActiveStore, accounts, reconciliation, jobs,
                options.Progress, deployment, ct);
        builder.AddDaemonHandler("install", submit);
        builder.AddDaemonHandler("repair", submit);
        builder.AddDaemonHandler("mod", submit);
        builder.AddDaemonHandler("pack", submit);
        builder.AddDaemonHandler("java", submit);
        Func<DaemonRequest, CancellationToken, Task<SubmitResolution>> launchSubmit =
            (request, ct) => LaunchSubmitAsync(
                request, () => minecraft.ActiveStore, accounts, accountSessions, launch, jobs, ct);
        builder.AddDaemonHandler("launch", launchSubmit);
    }

    private static async Task<SubmitResolution> SubmitAsync(
        DaemonRequest request,
        MinecraftPlugin minecraft,
        Func<IStore> storeAccessor,
        IAccountDirectory accounts,
        ReconciliationWorkflow reconciliation,
        IJobs jobs,
        IProgress<OperationProgress>? progress,
        MinecraftContentDeployment deployment,
        CancellationToken token)
    {
        var repair = request.Kind == "repair";
        var install = request.Kind == "install";
        var confirmKind = request.Kind is "mod" or "pack" or "java";
        if (!repair && !install && !confirmKind)
            return SubmitResolution.Refuse($"unknown operation kind '{request.Kind}'");
        if (string.IsNullOrWhiteSpace(request.Target))
            return SubmitResolution.Refuse("a submit needs a target instance");
        if (confirmKind && request is not { Revision: not null, Generation: not null })
            return SubmitResolution.Refuse(
                $"a {request.Kind} submit needs the pending revision and generation");

        var store = storeAccessor();
        var instances = new MinecraftInstanceRegistry(store);
        var subject = await instances.GetAsync(request.Target, token).ConfigureAwait(false);
        if (subject is null)
            return SubmitResolution.Refuse($"no instance '{request.Target}'");

        if ((install || repair)
            && !MinecraftLicense.Owns(
                await MinecraftLicense.AccountForAsync(accounts, subject, token)
                    .ConfigureAwait(false)))
        {
            return SubmitResolution.Refuse(
                "Minecraft game files can only be downloaded for a Microsoft account that owns "
                + "Minecraft: Java Edition. Run 'rl account login microsoft' and select the "
                + "account for Minecraft, then submit again. The account-free demo cannot run in "
                + "the daemon.");
        }

        var applyRequest = new ReconciliationApplyRequest(
            new ReconciliationTarget(subject.Id, MinecraftPlugin.Kind),
            DaemonSourceConsent(request.AllowSources),
            []);
        var (operationId, title) = request.Kind switch
        {
            "repair" => ($"instance:repair:{subject.Id}", "Repair " + subject.DisplayName),
            "install" => ($"instance:install:{subject.Id}", "Install " + subject.DisplayName),
            "mod" => ($"mod:apply:{subject.Id}", "Update mods on " + subject.DisplayName),
            "pack" => ($"pack:import:{subject.Id}", "Import pack into " + subject.DisplayName),
            _ => ($"java:install:{subject.Id}", "Install Java for " + subject.DisplayName),
        };

        return SubmitResolution.Accept(new SubmitSpec(operationId, title, async (operationProgress, runToken) =>
        {
            if (install || repair)
            {
                await MinecraftInstallSeal.BeginAsync(store, subject.Id, runToken)
                    .ConfigureAwait(false);
            }
            var orchestrator = new OperationOrchestrator(jobs, progress: operationProgress);
            var workflow = new ReconciliationOperationWorkflow(orchestrator, reconciliation);
            var result = repair
                ? await workflow.RepairAsync(operationId, applyRequest, runToken).ConfigureAwait(false)
                : await workflow.InstallAsync(operationId, applyRequest, runToken).ConfigureAwait(false);

            if (result.IsSuccess
                && result.Value is { Succeeded: true }
                && (install || repair || request.Kind is "pack" or "mod"))
            {
                try
                {
                    var plan = await deployment.PlanAsync(
                            subject.Id, ContentDeploymentMethods.Copy, runToken)
                        .ConfigureAwait(false);
                    await deployment.ApplyAsync(
                        new ContentDeploymentRequest(
                            subject.Id,
                            Confirmed: true,
                            Method: ContentDeploymentMethods.Copy,
                            ExpectedPlanHash: plan.PlanHash),
                        progress: null,
                        runToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return new OperationTerminal(OperationStatus.Failed, exception.Message);
                }
            }

            if (confirmKind
                && result.IsSuccess
                && result.Value is { Succeeded: true }
                && request is { Revision: { } revision, Generation: { } generation })
            {
                switch (request.Kind)
                {
                    case "mod":
                        await minecraft.CreateModRegistry(store)
                            .ConfirmAppliedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        break;
                    case "pack":
                        var activated = await minecraft.PackRegistry()
                            .ConfirmAppliedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        var provenance = activated.Provenance;
                        await new MinecraftInstanceRegistry(store).SetPackAsync(
                            subject.Id,
                            new MinecraftPackProvenance(
                                provenance.Format,
                                provenance.ProjectId,
                                provenance.Version,
                                provenance.Digest,
                                provenance.Name),
                            runToken).ConfigureAwait(false);
                        break;
                    default:
                        await minecraft.JavaRuntimeFacade(store)
                            .ConfirmManagedAsync(subject.Id, revision, generation, runToken)
                            .ConfigureAwait(false);
                        break;
                }
            }

            var summary = result.Diagnostics.Count == 0
                ? null
                : string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));
            if ((install || repair) && result.IsSuccess && result.Value is { Succeeded: true })
            {
                await MinecraftInstallSeal
                    .StampAsync(store, subject.Id, runToken)
                    .ConfigureAwait(false);
            }
            return new OperationTerminal(result.Status, summary);
        }));
    }

    /// <summary>Resolves a daemon <c>launch</c> submit: the target instance and the account it will
    /// play as are settled before the operation is acked, so a missing instance or account is a
    /// refusal rather than a failed operation. The accepted work streams through the daemon's
    /// progress sink while the supervised game process runs, and ends with a truthful terminal.</summary>
    private static async Task<SubmitResolution> LaunchSubmitAsync(
        DaemonRequest request,
        Func<IStore> storeAccessor,
        IAccountDirectory accounts,
        IAccountSessionBroker accountSessions,
        LaunchWorkflow launch,
        IJobs jobs,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Target))
            return SubmitResolution.Refuse("a launch submit needs a target instance");

        var instances = new MinecraftInstanceRegistry(storeAccessor());
        var instance = await instances.GetAsync(request.Target, token).ConfigureAwait(false);
        if (instance is null)
            return SubmitResolution.Refuse($"no instance '{request.Target}'");

        var account = await MinecraftLicense.AccountForAsync(accounts, instance, token)
            .ConfigureAwait(false);
        if (account is null)
        {
            return SubmitResolution.Refuse(
                $"no Microsoft account that owns Minecraft: Java Edition is selected for "
                + $"'{instance.Id}'; run 'rl account login microsoft' and select that account, or "
                + "use the explicit demo route via 'rl minecraft play --demo'");
        }
        if (account.IsOffline)
        {
            return SubmitResolution.Refuse(
                $"offline account '{account.Username}' cannot start Minecraft; sign in with a "
                + "Microsoft account that owns Minecraft: Java Edition, or use the explicit demo "
                + "route via 'rl minecraft play --demo'");
        }

        // A fresh id per submit lets a completed launch run again; reusing the instance id would
        // hand back the finished operation instead of starting another game.
        var operationId = $"launch:{instance.Id}:{Guid.NewGuid():N}";
        var title = "Launch " + instance.DisplayName;
        return SubmitResolution.Accept(new SubmitSpec(operationId, title, async (progress, runToken) =>
        {
            AccountSession? session = null;
            if (!account.IsOffline)
            {
                try
                {
                    session = await accountSessions.AcquireAsync(
                        account,
                        ["minecraft:java-session", "minecraft:elyby-session"],
                        runToken).ConfigureAwait(false);
                }
                catch (AccountProviderException exception)
                {
                    return new OperationTerminal(OperationStatus.Failed, exception.Message);
                }
            }

            var launchRequest = new ApplicationLaunchRequest(
                new LaunchTarget(instance.Id, MinecraftPlugin.Kind),
                Identity: LaunchIdentity.Named(IdentityValue(account)),
                Executable: instance.Java.Mode == MinecraftJavaMode.Explicit
                    ? instance.Java.Target
                    : null,
                AllowLaunch: true);
            var workflow = new LaunchOperationWorkflow(
                new OperationOrchestrator(jobs, progress: progress), launch);
            var result = session is null
                ? await workflow.LaunchAsync(operationId, launchRequest, runToken).ConfigureAwait(false)
                : await workflow.LaunchAsync(
                    operationId,
                    launchRequest,
                    SessionMaterial(session),
                    runToken).ConfigureAwait(false);
            return LaunchTerminal(result);
        }));
    }

    private static LaunchSecretMaterial SessionMaterial(AccountSession session)
    {
        var projection = session.ProjectCredential();
        return new LaunchSecretMaterial(
            MinecraftProductPlugin.Id,
            projection,
            projection.Reference,
            MinecraftLaunch.AccessToken,
            session.ExpiryUtc);
    }

    // An offline launch carries the UUID stored for this consumer, or the bare username that makes
    // the game derive the legacy name-based UUID; each online provider encodes a launch identity the
    // game decodes back into its access-token context.
    private static string IdentityValue(Account account) => account.Provider switch
    {
        _ when account.IsOffline => MinecraftOfflineIdentity.LaunchIdentity(account),
        AccountProviders.ElyBy => MinecraftLaunch.ElyByIdentity(
            account.Username, account.ProfileId ?? account.Username),
        _ => MinecraftLaunch.MicrosoftIdentity(
            account.Username, account.ProfileId ?? account.Username),
    };

    // The domain result is authoritative: a refused or failed process keeps a failed terminal, and
    // a launch blocked on journal recovery keeps the recovery decision rather than pretending fail.
    private static OperationTerminal LaunchTerminal(
        OperationResult<ApplicationLaunchResult> operation)
    {
        if (operation.Value is not { } result)
        {
            var diagnostic = operation.Diagnostics.Count == 0
                ? null
                : string.Join("; ", operation.Diagnostics.Select(item => item.Message));
            return new OperationTerminal(operation.Status, diagnostic);
        }

        var status = result.Succeeded
            ? OperationStatus.Succeeded
            : result.RecoveryRequired
                ? OperationStatus.RecoveryRequired
                : OperationStatus.Failed;
        var summary = new List<string>();
        if (result.Refusal is { } refusal)
            summary.Add(refusal.Message);
        else
        {
            if (!result.Started)
                summary.Add("The game process was not started.");
            else if (!result.Successful)
                summary.Add("The game process exited unsuccessfully.");
        }
        if (result.ExitCode is { } exitCode)
            summary.Add($"exit code {exitCode}");
        if (result.Error is not null)
            summary.Add(result.Error);
        if (result.Diagnostics is not null)
            summary.Add(result.Diagnostics);
        if (result.Caveat is not null)
            summary.Add(result.Caveat);
        if (result.Recovered.Count > 0)
            summary.Add("recovery: " + string.Join("; ", result.Recovered));
        return new OperationTerminal(
            status, summary.Count == 0 ? null : string.Join("; ", summary));
    }

    private static ReconciliationSourceConsent DaemonSourceConsent(string? value)
    {
        var prefixes = (value ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return prefixes.Any(prefix => string.Equals(prefix, "all", StringComparison.OrdinalIgnoreCase))
            ? ReconciliationSourceConsent.All
            : new ReconciliationSourceConsent(false, prefixes);
    }

}
