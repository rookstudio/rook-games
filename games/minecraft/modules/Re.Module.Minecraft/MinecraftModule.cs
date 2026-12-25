using System.Net.Http;
using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Doctor;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Platform.Local;
using Re.Product.Sharing;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Module.Minecraft;

/// <summary>Minecraft's product module: its ecosystem plugin, instances, Java, mods, packs,
/// snapshots, content-store maintenance and doctor probes. Accounts are consumed through the
/// shared broker and are owned by the account modules, not by this game.</summary>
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
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PayloadMetadata.Register(MinecraftPayloadJsonContext.Default);
        var services = builder.Services;
        var paths = services.Require<ProductPaths>();
        var workspace = services.Require<KernelWorkspace>();
        var reconciliation = services.Require<IReconciliationWorkflow>();
        var launch = services.Require<ILaunchWorkflow>();
        var http = services.Require<HttpClient>();
        var options = services.Require<ModuleOptions>();
        // Platform save snapshots are durable references the ecosystem cannot enumerate itself.
        // Older hosts do not publish the seam; collection then keeps its instance-only reachability.
        var contentReferences = services.Find<IContentReferences>();

        var accounts = services.Require<IAccountDirectory>();
        var accountSessions = services.Require<IAccountSessionBroker>();
        var accountLaunch = services.Require<IAccountLaunchWorkflow>();
        var selectedFiles = services.Find<ISelectedFileAccess>();
        var isGuest = string.Equals(
            builder.GetType().FullName,
            "Re.Sandbox.Guest.GuestModuleConfiguration",
            StringComparison.Ordinal);
        // Secret settings are withheld from guest configuration. In the guest the host injects the
        // CurseForge x-api-key header through the declared HTTP credential grant instead.
        var curseForgeApiKey = isGuest ? null : options.Setting("RELIB_CURSEFORGE_API_KEY");
        var minecraftCache = Path.Combine(paths.Cache, "minecraft");
        var scratch = Path.Combine(minecraftCache, "tmp");
        var metadataCache = Path.Combine(minecraftCache, "meta");
        var minecraft = new MinecraftPlugin(
            http,
            metadata: null,
            metadataCache: metadataCache,
            javaLocator: isGuest ? new Re.Eco.Minecraft.Java.GuestJavaLocator() : null,
            curseForgeApiKey: curseForgeApiKey,
            worldRoot: workspace.World,
            curseForgeHostAuth: isGuest);
        var icons = options.MachineReadable
            ? null
            : new InstanceIconStore(Path.Combine(minecraftCache, "icons"), scratch);
        var packBrowser = new Re.Eco.Minecraft.Packs.ModrinthPackBrowser(http);
        var packCache = Path.Combine(minecraftCache, "packs");

        builder.AddPlugin(MinecraftPlugin.Id, minecraft);
        builder.AddPlugin(VersionProductPlugin.Id, new VersionProductPlugin(minecraft));
        builder.AddPlugin(
            StatusProductPlugin.Id,
            new StatusProductPlugin(
                accounts, accountSessions, Path.Combine(paths.Data, "minecraft")));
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
            minecraft, reconciliation, options.Progress, deployment);
        var content = new MinecraftContentGame(minecraft, mods, workspace);
        var diagnostics = new MinecraftDiagnosticGame(minecraft, workspace);
        var captures = new MinecraftCaptureSource(minecraft, workspace);
        var updates = new MinecraftContentUpdateGame(minecraft, () => minecraft.ActiveStore, reconciliation);
        var installer = new MinecraftContentInstaller(
            () => minecraft.ActiveStore,
            deployment,
            Path.Combine(paths.Data, "minecraft", "install"),
            selectedFiles,
            scratch);
        var backups = new MinecraftBackupGame(
            () => minecraft.ActiveStore,
            workspace,
            saves,
            options.Setting(MinecraftBackupGame.PrismInstancesSetting),
            http: http,
            scratchDirectory: scratch);
        async Task DeleteStorage(MinecraftInstance instance, CancellationToken ct)
        {
            await deployment.ForgetAsync(instance, ct).ConfigureAwait(false);
            await InstanceStorageDeletion.DeleteAsync(workspace, instance, ct).ConfigureAwait(false);
        }
        // A provider-driven pack add creates its instance before the pack is applied. When any
        // later step fails, roll the new instance and every durable trace of it back so a retry
        // starts clean instead of finding a half-materialized instance.
        async Task RollbackPackInstanceAsync(string instanceId, CancellationToken ct)
        {
            var store = minecraft.ActiveStore;
            var registry = new MinecraftInstanceRegistry(store);
            MinecraftInstance? instance = null;
            try
            {
                instance = await registry.GetAsync(instanceId, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            try
            {
                await registry.DeleteAsync(instanceId, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            icons?.Remove(instanceId);
            if (instance is not null)
            {
                try
                {
                    await deployment.ForgetAsync(instance, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
                try
                {
                    await InstanceStorageDeletion.DeleteAsync(workspace, instance, ct)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                }
            }
            try
            {
                await store.DeleteAsync<MinecraftPackDesiredState>(
                    new EntityRef(MinecraftPackDesiredState.ComponentId, instanceId), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            try
            {
                await store.DeleteAsync<MinecraftModDesiredState>(
                    new EntityRef(MinecraftModDesiredState.ComponentId, instanceId), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            try
            {
                await store.DeleteAsync<MinecraftManagedJavaState>(
                    new EntityRef(MinecraftManagedJavaState.ComponentId, instanceId), ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
        }
        var curseForgeBrowser = minecraft.CreateCurseForgePackBrowser();
        var archiveImporter = new MinecraftArchiveImporter(
            () => minecraft.ActiveStore,
            minecraft,
            reconciliation,
            workspace,
            icons: icons,
            browser: packBrowser,
            packCache: packCache,
            deployment: deployment,
            curseForgeBrowser: curseForgeBrowser,
            lifecycle: packLifecycle,
            selectedFiles: selectedFiles,
            scratchDirectory: scratch,
            deleteStorage: DeleteStorage);
        PackOperationsAdapter CreatePackExchangeAdapter() => new(
            new MinecraftInstanceRegistry(minecraft.ActiveStore),
            minecraft.PackRegistry(PackProductPlugin.InstanceFileProbe(workspace)),
            reconciliation,
            workspace,
            minecraft.CurseForgePackResolver(),
            minecraft.CreateModRegistry(minecraft.ActiveStore),
            null,
            icons,
            packBrowser,
            packCache,
            deployment,
            curseForgeBrowser,
            packLifecycle,
            selectedFiles,
            scratch,
            RollbackPackInstanceAsync);
        var packExchange = new MinecraftPackExchange(
            packBrowser, curseForgeBrowser, CreatePackExchangeAdapter);
        var readiness = new MinecraftReadiness(
            accounts, () => minecraft.ActiveStore, content, saves, diagnostics, captures, updates,
            backups, deployment, installer, DeleteStorage,
            new MinecraftGameVersions(() => minecraft.ActiveStore, minecraft.CreateVersionCatalog),
            accountSessions,
            packLifecycle,
            archiveImporter, workspace.World, icons);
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
            machineReadable: options.MachineReadable,
            promptBridge: options.PromptBridge,
            deleteStorage: DeleteStorage,
            versionCatalog: minecraft.CreateVersionCatalog,
            launchGate: services.Find<IGameLaunchGate>(),
            updateGate: services.Find<IContentUpdateGate>(),
            deployment: deployment,
            accountLaunch: accountLaunch);
        builder.AddPlugin(MinecraftProductPlugin.Id, product);
        var surfaceRegistry = builder.Services.Find<IModuleSurfaceRegistry>();
        if (surfaceRegistry is not null)
            surfaceRegistry.Register(new MinecraftSurfaceProvider(
                minecraft, product, new InstanceFileEditor(workspace), packExchange));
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
                minecraft, reconciliation, workspace, options.Progress, icons,
                packBrowser,
                packCache,
                deployment,
                curseForgeBrowser,
                packLifecycle,
                selectedFiles,
                scratch));
        builder.AddPlugin(
            SnapshotProductPlugin.Id,
            new SnapshotProductPlugin(minecraft, saves, workspace));
        builder.AddPlugin(
            StoreProductPlugin.Id,
            new StoreProductPlugin(minecraft, workspace, contentReferences));
        builder.AddPlugin(
            WorldProductPlugin.Id,
            new WorldProductPlugin(
                workspace, Path.Combine(paths.Data, "minecraft"), selectedFiles, scratch));
        builder.AddPlugin(
            DiagnosticProductPlugin.Id,
            new DiagnosticProductPlugin(workspace, options.MachineReadable));
        builder.AddPlugin(
            CopyProductPlugin.Id,
            new CopyProductPlugin(workspace, icons));
        builder.AddPlugin(
            InstanceArchivePlugin.Id,
            new InstanceArchivePlugin(workspace, selectedFiles, scratch));
        builder.AddPlugin(
            ContentPackProductPlugin.Id,
            new ContentPackProductPlugin(workspace, selectedFiles, scratch));
        builder.AddPlugin(
            DefaultsProductPlugin.Id,
            new DefaultsProductPlugin());
        builder.AddPlugin(
            ServerProductPlugin.Id,
            new ServerProductPlugin(workspace));
        builder.AddPlugin(
            ComponentProductPlugin.Id,
            new ComponentProductPlugin(
                () => minecraft.CreateComponentService(minecraft.ActiveStore),
                selectedFiles,
                scratch));

        builder.AddShareGame(new MinecraftShareGame(
            () => minecraft.ActiveStore, minecraft, workspace, reconciliation, deployment,
            scratch));

        var inventory = new MinecraftInstanceInventoryInspection(() => minecraft.ActiveStore);
        builder.AddDoctorProbe(
            new MetadataCacheDoctorProbe(new MinecraftMetadataCacheInspection(metadataCache)));
        builder.AddDoctorProbe(new InstanceStorageDoctorProbe(inventory));
        builder.AddDoctorProbe(new JavaRuntimeDoctorProbe(inventory));
        builder.AddDoctorProbe(new ContentGenerationDoctorProbe(inventory));

    }
}
