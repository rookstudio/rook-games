using Re.Abi;
using Re.Accounts;
using Re.Application;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Reconciliation;
using Re.Module.Sdk;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using ReLib.Meta.Abstractions;
using Re.Vocab.Core;
using static Re.Module.Minecraft.MinecraftLauncherView;

namespace Re.Module.Minecraft;

internal sealed class MinecraftProductPlugin(
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    IReconciliationWorkflow? reconciliation = null,
    ILaunchWorkflow? launch = null,
    Func<IStore, MinecraftJavaRuntimeFacade>? java = null,
    IProgress<OperationProgress>? progress = null,
    InstanceIconStore? icons = null,
    bool machineReadable = false,
    bool promptBridge = false,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null,
    Func<IMinecraftVersionCatalog>? versionCatalog = null,
    IGameLaunchGate? launchGate = null,
    IContentUpdateGate? updateGate = null,
    MinecraftContentDeployment? deployment = null,
    IAccountLaunchWorkflow? accountLaunch = null) : IPlugin
{
    private IStore? _store;
    private IJobs? _jobs;
    private IInstanceOperations? _instanceOperations;

    internal static readonly PluginId Id = new("re.product.minecraft");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IInstanceOperations>(_ => InstanceOperations());
        builder.Export<Re.Module.Minecraft.IInstanceListing>(_ =>
            new MinecraftInstanceListing(new MinecraftInstanceRegistry(
                _store ?? throw new InvalidOperationException(
                    "The product instance registry is not active."))));
        builder.Export<IJavaOperations>(_ => new JavaOperationsAdapter(
            java?.Invoke(_store ?? throw new InvalidOperationException(
                "The product instance registry is not active."))
                ?? throw new InvalidOperationException(
                    "Java operations require the Minecraft runtime facade."),
            new MinecraftInstanceRegistry(_store ?? throw new InvalidOperationException(
                "The product instance registry is not active.")),
            reconciliation,
            reconciliation is null || _jobs is null
                ? null
                : new ReconciliationOperationWorkflow(
                    new OperationOrchestrator(_jobs, progress: progress), reconciliation)));
        // Register through [Command] metadata once per operations service. The instance and Java
        // plugins share this assembly, so the service type is what keeps their routes disjoint.
        builder.AddCommandsFromAssembly(
            typeof(MinecraftProductPlugin).Assembly, typeof(IInstanceOperations));
        builder.AddCommandsFromAssembly(
            typeof(MinecraftProductPlugin).Assembly, typeof(IJavaOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        _jobs = context.Jobs;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IInstanceOperations InstanceOperations()
    {
        if (_instanceOperations is not null)
            return _instanceOperations;
        var orchestrator = _jobs is null
            ? null
            : new OperationOrchestrator(_jobs, progress: progress);
        _instanceOperations = new InstanceOperationsAdapter(
            new MinecraftInstanceRegistry(_store ?? throw new InvalidOperationException(
                "The product instance registry is not active.")),
            accounts,
            accountSessions,
            reconciliation,
            reconciliation is null || orchestrator is null
                ? null
                : new ReconciliationOperationWorkflow(orchestrator, reconciliation),
            launch is null || orchestrator is null
                ? null
                : new LaunchOperationWorkflow(orchestrator, launch),
            icons,
            machineReadable,
            promptBridge,
            deleteStorage,
            versionCatalog,
            _store,
            launchGate,
            updateGate,
            deployment,
            accountLaunch,
            accountLaunch is null || orchestrator is null
                ? null
                : new AccountLaunchOperationWorkflow(orchestrator, accountLaunch));
        return _instanceOperations;
    }

    internal Task<ProductCommandResult> ConfigureInstanceAsync(
        InstanceConfigureInput input,
        CancellationToken ct) =>
        ((InstanceOperationsAdapter)InstanceOperations()).ConfigureAsync(input, ct);

    /// <summary>Launches an instance selected for a netplay guest through the same product launch
    /// path as <c>minecraft instance launch</c>. The local proxy address is a per-launch override;
    /// it is never written into the instance descriptor.</summary>
    internal async Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        var operations = InstanceOperations();
        var registry = new MinecraftInstanceRegistry(_store
            ?? throw new InvalidOperationException("The Minecraft instance registry is not active."));
        var instanceId = instance ?? (await registry.SelectedAsync(ct).ConfigureAwait(false))?.Id;
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return new NetplayJoinResult(
                false,
                "No Minecraft instance is selected.",
                "rl minecraft instance use NAME");
        }

        var result = await operations.ExecuteAsync(
            "instance.launch.join",
            new InstanceJoinLaunchInput(instanceId, host, port),
            context,
            ct).ConfigureAwait(false);
        if (result.Succeeded)
            return new NetplayJoinResult(true);
        var error = result.Error?.Message ?? "Minecraft launch failed.";
        return new NetplayJoinResult(false, error, result.Error?.Next);
    }
}

/// <summary>Runs an account-bound launch through the shared job contract. Secret material stays
/// host-side; the workflow resolves and disposes the material lease and returns only the launch
/// result.</summary>
internal sealed class AccountLaunchOperationWorkflow(
    OperationOrchestrator orchestrator,
    IAccountLaunchWorkflow workflow)
{
    public Task<OperationResult<ApplicationLaunchResult>> LaunchAsync(
        string operationId,
        ApplicationLaunchRequest request,
        AccountLaunchMaterialRequest materials,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(materials);
        var plan = new OperationPlan(operationId,
        [
            new OperationStage("prepare", "Prepare launch", 1, 1, 0),
            new OperationStage("launch", "Run supervised process", 8, 1, 0),
            new OperationStage("finalize", "Finalize launch", 1, 1, 0),
        ]);
        return orchestrator.RunResultAsync(
            plan,
            "Launch",
            async (execution, token) =>
            {
                token.ThrowIfCancellationRequested();
                execution.Report("prepare", 1, currentItem: request.Target.Subject);
                token.ThrowIfCancellationRequested();
                var outcome = await workflow.LaunchAsync(request, materials, token)
                    .ConfigureAwait(false);
                var result = outcome.Launch;
                execution.Report("launch", 1, currentItem: request.Target.Subject);
                if (!result.Succeeded)
                {
                    execution.AddDiagnostic(new OperationDiagnostic(
                        OperationDiagnosticSeverity.Error,
                        result.Refusal?.Code ?? "launch.failed",
                        result.Refusal?.Message ?? result.Error
                            ?? "The launched process did not complete successfully.",
                        Recoverable: result.RecoveryRequired));
                }
                token.ThrowIfCancellationRequested();
                execution.Report("finalize", 1, currentItem: request.Target.Subject);
                return result.Succeeded
                    ? OperationWorkResult<ApplicationLaunchResult>.Success(result)
                    : result.RecoveryRequired
                        ? OperationWorkResult<ApplicationLaunchResult>.RecoveryRequired(result)
                        : OperationWorkResult<ApplicationLaunchResult>.Failure(result);
            },
            ct: ct);
    }
}

/// <summary>Internal join launch request; not a CLI command because the address is always supplied
/// by the netplay provider's local proxy.</summary>
internal sealed record InstanceJoinLaunchInput(string Instance, string ServerAddress, int ServerPort);

internal sealed class JavaOperationsAdapter(
    MinecraftJavaRuntimeFacade java,
    MinecraftInstanceRegistry instances,
    IReconciliationWorkflow? reconciliation = null,
    ReconciliationOperationWorkflow? operations = null) : IJavaOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            if ((operation, input) is ("java.install", JavaInstallInput install))
                return await InstallAsync(install, ct);
            if ((operation, input) is ("java.list", JavaListInput))
                return await ListAsync(ct);

            var inspection = (operation, input) switch
            {
                ("java.select", JavaSelectInput value) =>
                    await SelectAsync(value, ct),
                ("java.doctor", JavaDoctorInput value) =>
                    await java.InspectAsync(await InstanceIdAsync(value.Instance, ct), ct),
                _ => throw new InvalidOperationException(
                    $"Java operation '{operation}' is not available in this build."),
            };
            return Inspected(inspection);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(ex.Message);
        }
    }

    private Task<MinecraftJavaInspection> SelectAsync(JavaSelectInput input, CancellationToken ct)
    {
        if (string.Equals(input.Runtime, "automatic", StringComparison.OrdinalIgnoreCase))
            return java.SetAsync(input.Instance, target: null, ct);
        if (string.Equals(input.Runtime, "managed", StringComparison.OrdinalIgnoreCase))
            return java.SetManagedAsync(input.Instance, ct);
        if (!Path.IsPathFullyQualified(input.Runtime))
            throw new ArgumentException(
                "Java runtime must be an absolute path, 'automatic', or 'managed'.");
        return java.SetAsync(input.Instance, input.Runtime, ct);
    }

    /// <summary>Installs a managed Java runtime for the selected instance: it selects the managed
    /// policy (resolving a pending generation over the network), applies the reconciliation that
    /// fetches and projects the runtime tree, and only on a full success promotes that exact
    /// pending generation to active. A refused, partial, or unsatisfied apply leaves the generation
    /// pending, so a launch still refuses rather than trusting an unmaterialized runtime.</summary>
    private async Task<ProductCommandResult> InstallAsync(
        JavaInstallInput input,
        CancellationToken ct)
    {
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                "Managed Java installation is not available in this build.");
        if (input.Major <= 0)
            return ProductCommandResult.Failure("A Java major version must be positive.");
        // Refuse a background request before SetManagedAsync resolves and records a pending
        // generation that no foreground operation would materialize.
        if (input.Background)
        {
            return ProductCommandResult.Failed(new ProductError(
                "minecraft.background-unavailable",
                "Background operations are not available in this build."));
        }

        var instanceId = await InstanceIdAsync(input.Instance, ct);
        var inspection = await java.InspectAsync(instanceId, ct);
        if (inspection.RequiredMajor is { } required && required != input.Major)
        {
            var message = $"Instance '{instanceId}' requires Java {required}, not {input.Major}.";
            var next = $"rl minecraft java install {required} --instance {instanceId}";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instanceId),
                new ResultField("Error code", "minecraft.java.major-mismatch"),
                new ResultField("Error", message),
                new ResultField("Next", next),
            ])
            {
                Error = new ProductError("minecraft.java.major-mismatch", message, next),
            };
        }

        var selected = await java.SetManagedAsync(instanceId, ct);
        if (selected.RequiredMajor is { } selectedRequired && selectedRequired != input.Major)
        {
            return ProductCommandResult.Failure(
                $"Instance '{instanceId}' requires Java {selectedRequired}, not {input.Major}.");
        }

        var pending = await java.PendingManagedAsync(instanceId, ct)
            ?? throw new InvalidOperationException(
                "No pending managed Java generation was prepared.");

        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instanceId, MinecraftPlugin.Kind),
            SourceConsent.Parse(input.AllowSources),
            []);
        // Fetching a JRE is a multi-minute download; route it through the operation workflow so its
        // speed and ETA draw live on stderr, exactly as instance install does. Fall back to the plain
        // workflow only in a build that wired no jobs service to carry the operation.
        ReconciliationApplyResult applied;
        if (operations is not null)
        {
            var outcome = await operations.InstallAsync(
                $"java:install:{instanceId}", request, ct);
            if (outcome.Value is not { } value)
            {
                var message = $"The Java runtime installation for '{instanceId}' did not complete "
                    + $"({outcome.Status}).";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instanceId),
                    new ResultField("Status", outcome.Status.ToString()),
                ])
                {
                    Error = new ProductError("minecraft.java.install-failed", message),
                };
            }
            applied = value;
        }
        else
        {
            applied = await reconciliation.InstallAsync(request, ct);
        }
        if (!applied.Succeeded)
        {
            var failed = applied.Failed.Count == 0
                ? "none"
                : string.Join("; ", applied.Failed.Select(failure =>
                    $"{failure.Step.Value}: {failure.Code}"));
            var message = failed == "none"
                ? $"The Java runtime installation for '{instanceId}' did not complete "
                    + $"({applied.Status})."
                : $"The Java runtime installation for '{instanceId}' failed: {failed}";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instanceId),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", failed),
            ])
            {
                Error = new ProductError("minecraft.java.install-failed", message),
            };
        }

        var confirmed = await java.ConfirmManagedAsync(
            instanceId, pending.State.Revision, pending.Generation.Generation, ct);
        var installed = new[]
        {
            new ResultField("Instance", confirmed.InstanceId),
            new ResultField("Mode", confirmed.Mode.ToString()),
            new ResultField("Executable", confirmed.SelectedJavaPath),
            new ResultField("Required major", confirmed.RequiredMajor?.ToString() ?? "unknown"),
            new ResultField("Applied", applied.Applied.ToString()),
        };
        return new RichProductResult(
            true, installed, ProductPresentation.Panel("Java installed", installed),
            new LauncherJavaInstallView(
                confirmed.InstanceId,
                confirmed.Mode.ToString(),
                confirmed.SelectedJavaPath,
                confirmed.RequiredMajor,
                applied.Applied));
    }

    /// <summary>Lists the Java runtime each instance resolves to — one row per instance, so a
    /// person can see at a glance what every game will run on without selecting one first. A single
    /// instance that cannot be inspected reports its error in its own row rather than failing the
    /// whole listing.</summary>
    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var selected = await instances.SelectedAsync(ct);
        var all = await instances.ListAsync(ct);
        if (all.Count == 0)
            return ProductCommandResult.Success("Java", "no instances")
                with { Payload = new LauncherJavaRuntimeList([]) };

        var fields = new List<ResultField>(all.Count);
        var rows = new List<IReadOnlyList<PresentedValue>>(all.Count);
        var runtimes = new List<LauncherJavaRuntimeView>(all.Count);
        foreach (var instance in all)
        {
            var isSelected = instance.Id == selected?.Id;
            var marker = isSelected ? " (selected)" : string.Empty;
            var name = ProductPresentation.Cell(
                instance.Id, isSelected ? Emphasis.Positive : Emphasis.Neutral);
            try
            {
                var inspection = await java.InspectAsync(instance.Id, ct);
                var major = inspection.RequiredMajor is { } required ? $" (Java {required})" : string.Empty;
                fields.Add(new ResultField(
                    instance.Id,
                    $"{inspection.Mode} \u2192 {inspection.SelectedJavaPath}{major}{marker}"));
                rows.Add([
                    name,
                    ProductPresentation.Cell(inspection.Mode.ToString()),
                    ProductPresentation.Cell(inspection.SelectedJavaPath, Emphasis.Muted),
                    ProductPresentation.Cell(
                        inspection.RequiredMajor is { } req ? $"Java {req}" : "any"),
                ]);
                runtimes.Add(new LauncherJavaRuntimeView(
                    instance.Id,
                    inspection.Mode.ToString(),
                    inspection.SelectedJavaPath,
                    inspection.RequiredMajor,
                    Error: null));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                fields.Add(new ResultField(instance.Id, $"unavailable: {ex.Message}{marker}"));
                rows.Add([
                    name,
                    ProductPresentation.Cell("unavailable", Emphasis.Negative),
                    ProductPresentation.Cell(ex.Message, Emphasis.Negative),
                    ProductPresentation.Cell(null),
                ]);
                runtimes.Add(new LauncherJavaRuntimeView(
                    instance.Id,
                    Mode: "unavailable",
                    Executable: null,
                    RequiredMajor: null,
                    Error: ex.Message));
            }
        }

        var view = ProductPresentation.Table(
            "Java runtimes", ["Instance", "Mode", "Runtime", "Requires"], rows);
        return new RichProductResult(
            true, fields, view, new LauncherJavaRuntimeList(runtimes));
    }

    private static ProductCommandResult Inspected(MinecraftJavaInspection inspection)
    {
        var fields = new[]
        {
            new ResultField("Instance", inspection.InstanceId),
            new ResultField("Mode", inspection.Mode.ToString()),
            new ResultField("Executable", inspection.SelectedJavaPath),
            new ResultField("Required major", inspection.RequiredMajor?.ToString() ?? "unknown"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Java: {inspection.InstanceId}", fields),
            new LauncherJavaRuntimeView(
                inspection.InstanceId,
                inspection.Mode.ToString(),
                inspection.SelectedJavaPath,
                inspection.RequiredMajor,
                Error: null));
    }

    private async Task<string> InstanceIdAsync(string? requested, CancellationToken ct) =>
        requested ?? (await instances.SelectedAsync(ct))?.Id
        ?? throw new InvalidOperationException(
            "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");
}

internal sealed class InstanceOperationsAdapter(
    MinecraftInstanceRegistry instances,
    IAccountDirectory accounts,
    IAccountSessionBroker accountSessions,
    IReconciliationWorkflow? reconciliation = null,
    ReconciliationOperationWorkflow? reconciliationOperations = null,
    LaunchOperationWorkflow? launchOperations = null,
    InstanceIconStore? icons = null,
    bool machineReadable = false,
    bool promptBridge = false,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null,
    Func<IMinecraftVersionCatalog>? versionCatalog = null,
    IStore? store = null,
    IGameLaunchGate? launchGate = null,
    IContentUpdateGate? updateGate = null,
    MinecraftContentDeployment? deployment = null,
    IAccountLaunchWorkflow? accountLaunch = null,
    AccountLaunchOperationWorkflow? accountLaunchOperations = null)
    : IInstanceOperations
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
                ("instance.play", PlayInput value) =>
                    await PlayAsync(value, context, ct),
                ("instance.create", InstanceCreateInput value) =>
                    await CreateAsync(value, ct),
                ("instance.list", InstanceListInput value) =>
                    await ListAsync(value, ct),
                ("instance.show", InstanceShowInput value) =>
                    await ShowAsync(value.Instance, ct),
                ("instance.use", InstanceUseInput value) =>
                    Result(await instances.SelectAsync(value.Instance, ct), selected: true),
                ("instance.rename", InstanceRenameInput value) =>
                    await RenameAsync(value, ct),
                ("instance.configure", InstanceConfigureInput value) =>
                    await ConfigureAsync(value, ct),
                ("instance.set-version", InstanceSetVersionInput value) =>
                    await SetVersionAsync(value, ct),
                ("instance.update-loader", InstanceUpdateLoaderInput value) =>
                    await UpdateLoaderAsync(value, ct),
                ("instance.group.list", InstanceGroupListInput) =>
                    await GroupListAsync(ct),
                ("instance.group.assign", InstanceGroupAssignInput value) =>
                    await GroupAssignAsync(value, ct),
                ("instance.group.clear", InstanceGroupClearInput value) =>
                    await GroupAssignAsync(
                        new InstanceGroupAssignInput(value.Instance, string.Empty), ct),
                ("instance.group.rename", InstanceGroupRenameInput value) =>
                    await GroupRenameAsync(value, ct),
                ("instance.note.set", InstanceNoteSetInput value) =>
                    await NoteSetAsync(value, ct),
                ("instance.note.clear", InstanceNoteClearInput value) =>
                    await NoteClearAsync(value, ct),
                ("instance.delete", InstanceDeleteInput value) =>
                    await DeleteAsync(value, ct),
                ("instance.plan", InstancePlanInput value) when reconciliation is not null =>
                    await PlanAsync(value, ct),
                ("instance.install", InstanceInstallInput { Background: true } value) =>
                    BackgroundRefusal(value.Demo),
                ("instance.repair", InstanceRepairInput { Background: true } value) =>
                    BackgroundRefusal(value.Demo),
                ("instance.install", InstanceInstallInput value)
                    when reconciliationOperations is not null =>
                    await ApplyAsync(value.Instance, value.AllowSources, repair: false, value.Demo, ct),
                ("instance.repair", InstanceRepairInput value)
                    when reconciliationOperations is not null =>
                    await ApplyAsync(value.Instance, value.AllowSources, repair: true, value.Demo, ct),
                ("instance.launch.join", InstanceJoinLaunchInput value)
                    when launchOperations is not null =>
                    await LaunchAsync(
                        new InstanceLaunchInput(value.Instance, AllowLaunch: true),
                        ct,
                        value.ServerAddress,
                        (ushort)value.ServerPort),
                ("instance.launch", InstanceLaunchInput value) when launchOperations is not null =>
                    await LaunchAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Instance operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftInstanceNotFoundException ex)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Error", ex.Message),
                new ResultField("Next", "rl minecraft play"),
                new ResultField("See also", "rl minecraft instance list"),
            ])
            {
                Error = new ProductError(
                    "minecraft.instance.not-found", ex.Message, "rl minecraft play"),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(ex.Message);
        }
    }

    /// <summary>A prompt may be asked when the host supplied a usable prompt. A plain
    /// <c>--json</c> run has no answer channel. The host reports prompt support explicitly through
    /// <c>ModuleOptions.PromptBridge</c>.</summary>
    private bool CanPrompt(IExecutionContext context) =>
        (!machineReadable || promptBridge) && context.CanPrompt;

    private async Task<ProductCommandResult> LaunchAsync(
        InstanceLaunchInput input,
        CancellationToken ct,
        string? serverAddress = null,
        ushort? serverPort = null)
    {
        if (input.Port is < 1 or > ushort.MaxValue)
        {
            return ProductCommandResult.Failure(
                $"--port must be between 1 and {ushort.MaxValue}.");
        }
        if (input.Server is not null && string.IsNullOrWhiteSpace(input.Server))
        {
            return ProductCommandResult.Failure(
                "--server needs a host name or address for a launch override; omit it to use the "
                + "instance's saved launch settings.");
        }
        if (input.Server is { } overrideServer)
            serverAddress = overrideServer.Trim();
        if (input.Port is { } overridePort)
            serverPort = (ushort)overridePort;

        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        LaunchGateDecision? decision = null;
        ContentUpdateGate? update = null;
        if (input.AllowLaunch)
        {
            if (launchGate is not null)
            {
                decision = await launchGate.PrepareLaunchAsync(
                    MinecraftReadiness.EcosystemId, instance.Id, ct).ConfigureAwait(false);
            }
            else if (updateGate is not null)
            {
                update = await updateGate.PrepareLaunchAsync(
                    MinecraftReadiness.EcosystemId, instance.Id, ct).ConfigureAwait(false);
            }
        }

        var warnings = new List<string>();
        if (decision is not null)
            warnings.AddRange(decision.Warnings);
        if (update?.Warning is { Length: > 0 } legacyWarning)
            warnings.Add(legacyWarning);
        if (decision is { Allowed: false })
        {
            var next = string.IsNullOrWhiteSpace(decision.Next)
                ? MinecraftSetup.PlayCommand
                : decision.Next;
            var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                ? "The installed Minecraft client is not the required version."
                : decision.BlockingReason;
            var error = new ProductError(
                $"{MinecraftPlugin.EcosystemId}.update-required",
                reason,
                next);
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance.Id),
                .. warnings.Select(warning => new ResultField("Warning", warning)),
                new ResultField("Error code", error.Code),
                new ResultField("Refusal", error.Message),
                new ResultField("Next", next),
            ],
            new MinecraftLaunchRefusalView(
                instance.Id,
                error.Code,
                error.Message,
                next,
                warnings.ToArray()))
            {
                Error = error,
            };
        }

        if (input.Demo && input.Account is not null)
        {
            return ProductCommandResult.Failure(
                "--demo starts the account-free official demo and does not take --account. "
                + "Choose a licensed Microsoft account or the demo, not both.");
        }

        Account? account = null;
        if (input.Demo)
        {
            if (input.Detach)
            {
                return ProductCommandResult.Failure(
                    "A demo launch cannot be detached; run it in the foreground or use a "
                    + "licensed Microsoft account.");
            }
        }
        else
        {
            if (input.Account is null && instance.SelectedAccountId is null)
            {
                account = await MinecraftLicense.AccountForAsync(accounts, instance, ct);
                if (account is null)
                {
                    const string message =
                        "No Microsoft account that owns Minecraft: Java Edition is selected.";
                    return WithLaunchRefusal(
                        new ProductCommandResult(false,
                        [
                            .. warnings.Select(warning => new ResultField("Warning", warning)),
                            new ResultField("Error", message),
                            new ResultField("Next", MinecraftLicense.CapabilityLoginCommand),
                            new ResultField("Or", "rl minecraft instance launch " + instance.Id
                                + " --demo --allow-launch"),
                        ])
                        {
                            Error = new ProductError(
                                "minecraft.license-required",
                                message,
                                MinecraftLicense.CapabilityLoginCommand),
                        },
                        instance.Id,
                        warnings);
                }
            }
            account ??= await LaunchAccountAsync(input.Account, instance.SelectedAccountId, ct);

            // An offline account has never proved a licence, so it cannot start the game even
            // without --offline. --offline additionally requires the resolved account itself to
            // carry the official Microsoft ownership proof.
            if (input.Offline && !MinecraftLicense.Owns(accountSessions, account))
                return WithWarnings(
                    WithLaunchRefusal(MinecraftLicense.OfflineRefusal(), instance.Id, warnings),
                    warnings);
            if (!input.Offline && account.IsOffline)
            {
                var offlineRefusal = new ProductError(
                    "minecraft.license-required",
                    "An offline account cannot start Minecraft. Sign in with a Microsoft account "
                    + "that owns Minecraft: Java Edition, use --offline with that licensed account, "
                    + "or start the official demo with --demo.",
                    MinecraftLicense.CapabilityLoginCommand);
                return WithWarnings(
                    WithLaunchRefusal(
                        new ProductCommandResult(false,
                        [
                            new ResultField("Error code", offlineRefusal.Code),
                            new ResultField("Refusal", offlineRefusal.Message),
                            new ResultField("Next", MinecraftLicense.CapabilityLoginCommand),
                            new ResultField("Or", "rl minecraft instance launch " + instance.Id
                                + " --demo --allow-launch"),
                        ])
                        {
                            Error = offlineRefusal,
                        },
                        instance.Id,
                        warnings),
                    warnings);
            }
        }

        MinecraftSession? session = null;
        {
            var online = account is { IsOffline: false } && !input.Offline && !input.Demo;
            ApplicationLaunchRequest BuildRequest(string identity, bool allowLaunch) =>
                new(
                    new LaunchTarget(instance.Id, MinecraftPlugin.Kind),
                    LaunchIdentity.Named(identity),
                    Executable: instance.Java.Mode == MinecraftJavaMode.Explicit
                        ? instance.Java.Target
                        : null,
                    AllowLaunch: allowLaunch,
                    Offline: input.Offline || input.Demo,
                    ServerAddress: serverAddress,
                    ServerPort: serverPort,
                    Detach: input.Detach);
            if (online)
            {
                if (!accountSessions.Supports(account!, MinecraftLaunch.SessionCapability))
                {
                    var sessionRefusal = new ProductError(
                        "minecraft.session-unavailable",
                        $"Account '{account!.Username}' cannot start an online Minecraft session: "
                        + "its account provider does not advertise Minecraft game sessions. Sign in "
                        + "with an account provider that supports Minecraft: Java Edition, or start "
                        + "the official demo with --demo.",
                        MinecraftLicense.DemoCommand);
                    return WithWarnings(
                        WithLaunchRefusal(
                            new ProductCommandResult(false,
                            [
                                new ResultField("Error code", sessionRefusal.Code),
                                new ResultField("Refusal", sessionRefusal.Message),
                                new ResultField("Next", MinecraftLicense.CapabilityLoginCommand),
                                new ResultField("Or", MinecraftLicense.DemoCommand),
                            ])
                            {
                                Error = sessionRefusal,
                            },
                            instance.Id,
                            warnings),
                        warnings);
                }
                if (accountLaunch is null || accountLaunchOperations is null)
                {
                    return WithWarnings(
                        WithLaunchRefusal(
                            ProductCommandResult.Failure(
                                "Online Minecraft launch needs the host account launch workflow, "
                                + "which this build did not wire."),
                            instance.Id,
                            warnings),
                        warnings);
                }
                try
                {
                    session = await MinecraftSession.ResolveAsync(
                        accountLaunch,
                        account!,
                        BuildRequest(
                            MinecraftSession.ProvisionalLaunchIdentity(account!),
                            allowLaunch: false),
                        ct).ConfigureAwait(false);
                }
                catch (AccountProviderException exception)
                {
                    return WithWarnings(
                        WithLaunchRefusal(
                            ProductCommandResult.Failure(exception.Message),
                            instance.Id,
                            warnings),
                        warnings);
                }
            }

            var identity = input.Demo
                ? MinecraftLaunch.DemoIdentity(DemoName(input))
                : input.Offline || account!.IsOffline
                    ? MinecraftOfflineIdentity.LaunchIdentity(account!)
                    : session!.LaunchIdentity;
            var request = BuildRequest(identity, input.AllowLaunch);
            var operationId = StableOperationId("launch", instance.Id);
            OperationResult<ApplicationLaunchResult> operationResult;
            if (online)
            {
                operationResult = await accountLaunchOperations!.LaunchAsync(
                    operationId,
                    request,
                    MinecraftSession.MaterialRequest(account!),
                    ct).ConfigureAwait(false);
            }
            else
            {
                operationResult = await launchOperations!.LaunchAsync(operationId, request, ct)
                    .ConfigureAwait(false);
            }
            // A failed or recovery-required launch still carries its domain result; render it so
            // the operator sees the refusal, exit code or recovery decision rather than a bare
            // status.
            if (operationResult.Value is not { } result)
                return OperationFailure(operationResult);

            var fields = new List<ResultField>();
            fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
            fields.AddRange(
            [
                new ResultField("Operation", operationResult.OperationId),
                new ResultField("Status", operationResult.Status.ToString()),
                new ResultField("Instance", result.Subject.Id),
                new ResultField("Account", account?.Id ?? "demo"),
                new ResultField(
                    "Mode",
                    input.Demo
                        ? "official demo"
                        : input.Offline
                            ? "offline identity"
                            : account!.IsOffline ? "offline account" : "online session"),
                new ResultField("Approval", result.Approved ? "approved" : "not approved"),
                new ResultField("Process", result.Started
                    ? result.Successful ? "completed successfully" : "failed"
                    : "not started"),
                new ResultField("Consent", result.Consent),
            ]);
            if (result.Detached)
                fields.Add(new ResultField("Detached", result.SessionId ?? "yes"));
            if (result.Preview is { Description: var preview })
            {
                fields.Add(new ResultField("Executable", preview.Executable));
                fields.Add(new ResultField("Working directory", preview.WorkingArea));
                fields.Add(new ResultField("Arguments", PreviewArguments(preview.Arguments)));
            }
            if (update is { Attempted: true })
            {
                fields.Add(new ResultField(
                    "Update",
                    update.Updated
                        ? $"updated {update.FromVersion ?? "?"} -> {update.ToVersion ?? "?"}"
                        : update.Warning ?? "checked; no update"));
            }
            if (result.Refusal is { } refusal)
            {
                fields.Add(new ResultField("Error code", refusal.Code));
                fields.Add(new ResultField("Refusal", refusal.Message));
                if (refusal.Next is { } next)
                    fields.Add(new ResultField("Next", next));
            }
            else if (!result.Approved)
                fields.Add(new ResultField(
                    "Next",
                    input.Demo
                        ? $"rl minecraft instance launch {instance.Id} --demo"
                            + (string.IsNullOrWhiteSpace(input.DemoName)
                                ? string.Empty
                                : $" --demo-name {input.DemoName}")
                            + " --allow-launch"
                        : $"rl minecraft instance launch {instance.Id} --allow-launch "
                            + $"--account {account!.Id}"));
            if (result.ExitCode is not null)
                fields.Add(new ResultField("Exit code", result.ExitCode.Value.ToString()));
            if (result.Error is not null)
                fields.Add(new ResultField("Error", result.Error));
            if (result.Diagnostics is not null)
                fields.Add(new ResultField("Process output", result.Diagnostics));
            if (result.Caveat is not null)
                fields.Add(new ResultField("Caveat", result.Caveat));
            if (result.Recovered.Count > 0)
                fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));
            // Exit success needs both the domain outcome and the operation status: a declined dry run
            // succeeds domain-side with a successful operation, while a refused launch fails either way.
            var launchFailure = result.Refusal is { } launchRefusal
                ? new ProductError(launchRefusal.Code, launchRefusal.Message, launchRefusal.Next)
                : !result.Succeeded || !operationResult.IsSuccess
                    ? FirstOperationError(operationResult.Diagnostics)
                        ?? new ProductError(
                            "minecraft.launch-failed",
                            result.Error
                                ?? $"The launch did not succeed ({operationResult.Status}).")
                    : null;
            return new ProductCommandResult(
                result.Succeeded && operationResult.IsSuccess,
                fields,
                new LauncherLaunchResult(
                    operationResult.OperationId,
                    operationResult.Status.ToString(),
                    result.Subject.Id,
                    account?.Id ?? "demo",
                    result.Approved,
                    result.Started,
                    result.Successful,
                    result.Consent,
                    result.Refusal?.Message,
                    result.ExitCode,
                    result.Error,
                    result.Diagnostics,
                    result.Caveat,
                    result.Recovered))
            {
                Error = launchFailure,
            };
        }
    }

    private async Task<Account> LaunchAccountAsync(
        string? explicitAccount,
        string? instanceAccount,
        CancellationToken ct)
    {
        if (explicitAccount is not null)
            return await RequiredAccountAsync(explicitAccount, "explicit launch", ct);
        if (instanceAccount is not null)
            return await RequiredAccountAsync(instanceAccount, "instance-selected", ct);
        return await MinecraftLicense.AccountForAsync(accounts, instance: null, ct)
            ?? throw new InvalidOperationException(
                "No Microsoft account that owns Minecraft: Java Edition is selected.");
    }

    private async Task<Account?> OptionalAccountAsync(
        string? accountId,
        CancellationToken ct) => accountId is null
            ? null
            : await RequiredAccountAsync(accountId, "instance", ct);

    private async Task<Account> RequiredAccountAsync(
        string accountId,
        string selection,
        CancellationToken ct) =>
        await accounts.ResolveAsync(accountId, ct)
        ?? throw new InvalidOperationException(
            $"The {selection} account '{accountId}' does not exist.");

    private async Task<ProductCommandResult> CreateAsync(
        InstanceCreateInput input,
        CancellationToken ct)
    {
        if (!TryLoader(
                input.Loader?.ToString(),
                input.LoaderVersion,
                out var loader,
                out var failure))
            return ProductCommandResult.Failure(failure!);

        if (input.Fullscreen && input.Windowed)
            return ProductCommandResult.Failure(
                "--fullscreen and --windowed are mutually exclusive.");
        if (!TryCreatedJava(input.Java, out var java, out var javaFailure))
            return ProductCommandResult.Failure(javaFailure!);

        MinecraftLaunchSettings? launch = null;
        if (input.MinMemoryMiB is not null || input.MaxMemoryMiB is not null
            || input.Width is not null || input.Height is not null
            || input.Fullscreen || input.Windowed || input.JvmArgs is not null)
        {
            var defaults = store is null
                ? MinecraftDefaults.BuiltIn
                : await new MinecraftDefaultsRegistry(store).LoadAsync(ct).ConfigureAwait(false);
            var baseline = defaults.ToLaunchSettings();
            launch = baseline with
            {
                MinimumMemoryMiB = input.MinMemoryMiB ?? baseline.MinimumMemoryMiB,
                MaximumMemoryMiB = input.MaxMemoryMiB ?? baseline.MaximumMemoryMiB,
                Width = input.Width ?? baseline.Width,
                Height = input.Height ?? baseline.Height,
                Fullscreen = input.Fullscreen
                    || (!input.Windowed && baseline.Fullscreen),
                ExtraJvmArguments = input.JvmArgs is null
                    ? baseline.ExtraJvmArguments
                    : input.JvmArgs.Split(
                        (char[]?)null,
                        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            };
        }

        var selectedAccount = await OptionalAccountAsync(input.Account, ct);
        var instance = await instances.CreateAsync(new CreateMinecraftInstance(
            MinecraftInstanceRules.Canonicalize(input.Name, nameof(input.Name)),
            input.Name, input.Version, loader, selectedAccount?.Id,
            Java: java, Launch: launch,
            Group: input.Group, Notes: input.Notes), ct);

        // The first instance a person creates becomes the selected one, so the commands that follow
        // -- java select, install, launch -- act on it without a separate `instance use`. A later
        // create leaves an existing selection alone, so it never silently moves what a person is
        // working on.
        var alreadySelected = await instances.SelectedAsync(ct);
        if (alreadySelected is null)
        {
            await instances.SelectAsync(instance.Id, ct);
            return Result(instance, selected: true);
        }

        return Result(instance, instance.Id == alreadySelected.Id);
    }

    /// <summary>The guided first run: resolve a Microsoft account that owns Minecraft: Java
    /// Edition (or the account-free demo), resolve or create the instance, install what is missing
    /// under explicit consent, then launch under explicit consent. It never creates an offline
    /// account. Every intermediate refusal names the exact command that continues.</summary>
    private async Task<ProductCommandResult> PlayAsync(
        PlayInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (reconciliationOperations is null || launchOperations is null)
        {
            var error = new ProductError(
                "minecraft.play-unavailable",
                "Play needs the install and launch workflows, which this build did not wire.",
                "rl minecraft instance list");
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", error.Code),
                    new ResultField("Error", error.Message),
                    new ResultField("Next", error.Next!),
                ],
                PlayPayload(account: null, instance: null, error.Next))
            {
                Error = error,
            };
        }

        var fields = new List<ResultField>();
        var accountResolution = await ResolvePlayAccountAsync(input, context, fields, ct)
            .ConfigureAwait(false);
        var account = accountResolution.Account;
        if (account is null)
        {
            var error = accountResolution.Error
                ?? new ProductError(
                    "minecraft.account-required",
                    "No usable Minecraft account was resolved.");
            return new ProductCommandResult(
                false,
                fields,
                PlayPayload(account: null, instance: null, error.Next))
            {
                Error = error,
            };
        }

        var instanceResolution = await ResolvePlayInstanceAsync(
                input, input.Demo ? null : account.Id, context, fields, ct)
            .ConfigureAwait(false);
        var instance = instanceResolution.Instance;
        if (instance is null)
        {
            var error = instanceResolution.Error
                ?? new ProductError(
                    "minecraft.instance-required",
                    "No Minecraft instance was resolved.");
            return new ProductCommandResult(
                false,
                fields,
                PlayPayload(account, instance: null, error.Next))
            {
                Error = error,
            };
        }

        fields.Add(new ResultField("Instance", instance.Id));
        fields.Add(new ResultField("Minecraft", instance.GameVersion));
        var play = new LauncherPlayView(
            account.Id,
            account.Username,
            account.Provider,
            instance.Id,
            instance.GameVersion,
            Loader(instance.Loader));

        var needsInstall = instance.Install.ActiveSeal is null
            || instance.Install.PendingSeal is not null;
        if (needsInstall)
        {
            if (!input.Demo && !MinecraftLicense.Owns(accountSessions, account))
            {
                var refusal = MinecraftLicense.Refusal(allowDemo: true);
                var error = refusal.Error!;
                return refusal with
                {
                    Fields = [.. fields, .. refusal.Fields],
                    Payload = play with { Next = error.Next },
                };
            }

            var sourcesResolution = await ResolvePlaySourceConsentAsync(
                    input, instance, context, fields, ct)
                .ConfigureAwait(false);
            var sources = sourcesResolution.Sources;
            if (sources is null)
            {
                var error = sourcesResolution.Error
                    ?? new ProductError(
                        "minecraft.sources",
                        "Downloads need consent; pass --allow-sources or --yes.");
                return new ProductCommandResult(false, fields, play with { Next = error.Next })
                {
                    Error = error,
                };
            }

            var install = await ApplyAsync(instance.Id, sources, repair: false, input.Demo, ct)
                .ConfigureAwait(false);
            fields.Add(new ResultField("Install", install.Succeeded ? "installed" : "failed"));
            play = play with { Install = install.Succeeded ? "installed" : "failed" };
            if (!install.Succeeded)
            {
                var error = install.Error
                    ?? new ProductError(
                        "minecraft.install-failed",
                        "The Minecraft installation did not succeed.");
                fields.AddRange(install.Fields);
                return new ProductCommandResult(false, fields, play with { Next = error.Next })
                {
                    Error = error,
                };
            }
        }
        else
        {
            fields.Add(new ResultField("Install", "already installed"));
            play = play with { Install = "already-installed" };
        }

        var demoFlags = input.Demo
            ? "--demo"
                + (string.IsNullOrWhiteSpace(input.OfflineName)
                    ? string.Empty
                    : $" --offline-name {input.OfflineName}")
                + " "
            : string.Empty;
        var consentFlags = demoFlags + "--allow-launch";
        var launchConsent = input.AllowLaunch || input.Yes;
        if (!launchConsent)
        {
            var asked = await AskYesAsync(
                context, $"Launch {instance.DisplayName} now?", ct).ConfigureAwait(false);
            if (asked is null)
            {
                const string message = "Starting the game needs consent; this run cannot ask.";
                var next = PlayCommandFor(instance, consentFlags);
                fields.Add(new ResultField("Error", message));
                fields.Add(new ResultField("Next", next));
                return new ProductCommandResult(
                    false, fields,
                    play with { Next = next })
                {
                    Error = new ProductError("minecraft.consent-required", message, next),
                };
            }
            launchConsent = asked == true;
        }

        if (!launchConsent)
        {
            fields.Add(new ResultField("Launch", "not started"));
            fields.Add(new ResultField("Next", PlayCommandFor(instance, consentFlags)));
            return new ProductCommandResult(
                true, fields,
                play with { Next = PlayCommandFor(instance, consentFlags) });
        }

        var launch = await LaunchAsync(
            new InstanceLaunchInput(
                instance.Id, input.Demo ? null : account.Id,
                AllowLaunch: true, Offline: input.Offline, Demo: input.Demo,
                DemoName: input.OfflineName), ct)
            .ConfigureAwait(false);
        fields.Add(new ResultField("Launch", launch.Succeeded ? "started" : "failed"));
        var launchData = launch.Payload as LauncherLaunchResult;
        play = play with
        {
            Launch = launch.Succeeded ? "started" : "failed",
            LaunchResult = launchData,
        };
        if (!launch.Succeeded)
        {
            var error = launch.Error
                ?? new ProductError(
                    "minecraft.launch-failed",
                    "The Minecraft launch did not succeed.");
            fields.AddRange(launch.Fields);
            return new ProductCommandResult(false, fields, play with { Next = error.Next })
            {
                Error = error,
            };
        }

        // The launch result repeats the instance and account the guided result already named; the
        // rest of its detail (operation, process, exit code) is what a person needs after a start.
        fields.AddRange(launch.Fields.Where(field =>
            field.Label is not ("Account" or "Instance")));
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Minecraft ready", fields), play);
    }

    /// <summary>Resolves the account the guided run uses. An explicit --account must already
    /// exist, and the selected account is reused. With --demo the run uses a synthetic local demo
    /// identity, never a stored account. With neither and no selected account the run refuses and
    /// names the Microsoft login: it never creates an offline account.</summary>
    private async Task<(Account? Account, ProductError? Error)> ResolvePlayAccountAsync(
        PlayInput input,
        IExecutionContext context,
        List<ResultField> fields,
        CancellationToken ct)
    {
        if (input.Demo)
        {
            if (input.Account is not null)
            {
                const string message =
                    "--demo starts the account-free official demo and does not take --account.";
                fields.Add(new ResultField("Error", message));
                return (null, new ProductError("minecraft.demo-account", message));
            }
            var name = input.OfflineName;
            if (name is null)
            {
                var answer = await TryAskAsync(context, "Demo player name", "Player", ct)
                    .ConfigureAwait(false);
                name = string.IsNullOrWhiteSpace(answer) ? "Player" : answer.Trim();
            }
            if (!IsValidOfflineName(name))
            {
                var message =
                    $"Demo player name '{name}' is invalid. Use 3-16 ASCII letters, digits or "
                    + "underscores.";
                fields.Add(new ResultField("Error", message));
                return (null, new ProductError("minecraft.demo-name", message));
            }
            var demo = new Account
            {
                Id = "demo",
                Provider = "demo",
                Username = name,
            };
            AddAccountFields(fields, demo);
            fields.Add(new ResultField("License", "official demo; no Microsoft account required"));
            return (demo, null);
        }

        if (input.Account is { } reference)
        {
            var resolved = await accounts.ResolveAsync(reference, ct).ConfigureAwait(false);
            if (resolved is null)
            {
                var message = $"Account '{reference}' does not exist.";
                fields.Add(new ResultField("Error", message));
                fields.Add(new ResultField("Next", MinecraftLicense.CapabilityLoginCommand));
                fields.Add(new ResultField("Or", MinecraftLicense.DemoCommand));
                return (null, new ProductError(
                    "minecraft.account-not-found", message, MinecraftLicense.CapabilityLoginCommand));
            }
            AddAccountFields(fields, resolved);
            return (resolved, null);
        }

        var selected = await MinecraftLicense.AccountForAsync(accounts, instance: null, ct)
            .ConfigureAwait(false);
        if (selected is not null)
        {
            AddAccountFields(fields, selected);
            return (selected, null);
        }

        const string missing =
            "No Microsoft account that owns Minecraft: Java Edition is selected.";
        fields.Add(new ResultField("Error", missing));
        fields.Add(new ResultField("Next", MinecraftLicense.CapabilityLoginCommand));
        fields.Add(new ResultField("Or", MinecraftLicense.DemoCommand));
        return (null, new ProductError(
            "minecraft.license-required", missing, MinecraftLicense.CapabilityLoginCommand));
    }

    private static void AddAccountFields(List<ResultField> fields, Account account)
    {
        fields.Add(new ResultField("Account", account.Id));
        fields.Add(new ResultField("Username", account.Username));
        fields.Add(new ResultField("Provider", account.Provider));
    }

    /// <summary>An offline display name is 3-16 ASCII letters, digits or underscores.</summary>
    private static bool IsValidOfflineName(string name) =>
        name is { Length: >= 3 and <= 16 }
        && name.All(character => character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9'
            or '_');

    /// <summary>The local demo profile name, refusing an invalid one before a process is described.</summary>
    private static string DemoName(InstanceLaunchInput input)
    {
        var name = string.IsNullOrWhiteSpace(input.DemoName) ? "Player" : input.DemoName.Trim();
        if (!IsValidOfflineName(name))
        {
            throw new InvalidOperationException(
                "The demo player name must be 3-16 ASCII letters, digits or underscores.");
        }
        return name;
    }

    /// <summary>Resolves the instance the guided run installs and launches: a named instance, the
    /// selected one, the first existing one without a selection, or a newly created Main. A new
    /// instance takes an explicit --game-version or the catalog's recommended release; resolution
    /// failure names --game-version rather than inventing a version.</summary>
    private async Task<(MinecraftInstance? Instance, ProductError? Error)> ResolvePlayInstanceAsync(
        PlayInput input,
        string? accountId,
        IExecutionContext context,
        List<ResultField> fields,
        CancellationToken ct)
    {
        if (input.Name is { } name)
        {
            if (await instances.GetAsync(name, ct).ConfigureAwait(false) is { } existing)
            {
                await instances.SelectAsync(existing.Id, ct).ConfigureAwait(false);
                return (existing, null);
            }
        }
        else if (await instances.SelectedAsync(ct).ConfigureAwait(false) is { } selected)
        {
            return (selected, null);
        }
        else
        {
            var all = await instances.ListAsync(ct).ConfigureAwait(false);
            if (all.Count > 0)
            {
                await instances.SelectAsync(all[0].Id, ct).ConfigureAwait(false);
                return (all[0], null);
            }
        }

        // A new instance is the only place version and loader are chosen; an existing instance keeps
        // its immutable version. --yes promises no prompts, so it takes the recommended release and
        // vanilla unless flags already decided.
        var prompt = CanPrompt(context) && !input.Yes;
        string? version = input.GameVersion;
        if (version is null)
        {
            if (prompt)
            {
                version = await MinecraftPlayChooser.ChooseVersionAsync(
                    context.Prompt, versionCatalog, ct).ConfigureAwait(false);
                if (version is null)
                {
                    const string message =
                        "No supported Minecraft version was chosen. Pass --game-version.";
                    var next = $"rl minecraft play {input.Name ?? "Main"} "
                        + "--game-version VERSION --yes";
                    fields.Add(new ResultField("Error", message));
                    fields.Add(new ResultField("Next", next));
                    return (null, new ProductError("minecraft.version-required", message, next));
                }
            }
            else
            {
                version = await RecommendedVersionAsync(ct).ConfigureAwait(false);
                if (version is null)
                {
                    const string message =
                        "No game version was given and the version catalog could not be read. "
                        + "Pass --game-version and re-run.";
                    var next = $"rl minecraft play {input.Name ?? "Main"} --game-version VERSION --yes";
                    fields.Add(new ResultField("Error", message));
                    fields.Add(new ResultField("Next", next));
                    return (null, new ProductError(
                        "minecraft.version-catalog-unavailable", message, next));
                }
            }
            fields.Add(new ResultField("Resolved version", version));
        }

        var choice = await ResolvePlayLoaderAsync(
            input, version, prompt, context, fields, ct).ConfigureAwait(false);
        if (!choice.Valid)
            return (null, choice.Error);
        var loader = choice.Loader;

        var displayName = input.Name ?? "Main";
        var created = await instances.CreateAsync(
            new CreateMinecraftInstance(
                MinecraftInstanceRules.Canonicalize(displayName, nameof(displayName)),
                displayName,
                version,
                loader,
                accountId),
            ct).ConfigureAwait(false);
        if (await instances.SelectedAsync(ct).ConfigureAwait(false) is null)
            await instances.SelectAsync(created.Id, ct).ConfigureAwait(false);
        return (created, null);
    }

    private sealed record PlayLoaderChoice(
        MinecraftLoader? Loader,
        bool Valid,
        ProductError? Error = null);

    /// <summary>Resolves the loader for a new instance. An explicit --loader wins; without one an
    /// interactive terminal asks, and a non-interactive run keeps vanilla. A loader without a
    /// version asks for one when the terminal allows it.</summary>
    private async Task<PlayLoaderChoice> ResolvePlayLoaderAsync(
        PlayInput input,
        string version,
        bool prompt,
        IExecutionContext context,
        List<ResultField> fields,
        CancellationToken ct)
    {
        if (input.Loader is null && input.LoaderVersion is not null)
        {
            const string message =
                "--loader-version requires a --loader (fabric, quilt, forge, neoforge or liteloader).";
            var next = PlayLoaderNext(input, version, "fabric");
            fields.Add(new ResultField("Error", message));
            fields.Add(new ResultField("Next", next));
            return new(null, false, new ProductError("minecraft.loader-version-requires-loader", message, next));
        }

        LoaderKind? chosen = input.Loader;
        if (chosen is null)
        {
            if (!prompt)
            {
                fields.Add(new ResultField("Loader", "vanilla"));
                return new(null, true);
            }
            chosen = await MinecraftPlayChooser.ChooseLoaderAsync(context.Prompt, ct)
                .ConfigureAwait(false);
            if (chosen is null)
            {
                fields.Add(new ResultField("Loader", "vanilla"));
                return new(null, true);
            }
        }

        var loaderVersion = input.LoaderVersion;
        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            if (!prompt)
            {
                var message = $"{chosen.Value.ToString().ToLowerInvariant()} requires --loader-version.";
                var next = PlayLoaderNext(input, version, chosen.Value.ToString().ToLowerInvariant());
                fields.Add(new ResultField("Error", message));
                fields.Add(new ResultField("Next", next));
                return new(null, false, new ProductError("minecraft.loader-version-required", message, next));
            }

            loaderVersion = await MinecraftPlayChooser.ChooseLoaderVersionAsync(
                context.Prompt, versionCatalog, chosen.Value, version, ct).ConfigureAwait(false);
            if (loaderVersion is null)
            {
                var familyName = chosen.Value.ToString().ToLowerInvariant();
                var message =
                    $"No {familyName} version was chosen for Minecraft {version}. "
                    + "Pass --loader-version.";
                var next = PlayLoaderNext(input, version, familyName);
                fields.Add(new ResultField("Error", message));
                fields.Add(new ResultField("Next", next));
                return new(null, false, new ProductError("minecraft.loader-version-required", message, next));
            }
        }

        if (!TryLoader(chosen.Value.ToString(), loaderVersion, out var loader, out var failure))
        {
            var next = PlayLoaderNext(input, version, chosen.Value.ToString().ToLowerInvariant());
            fields.Add(new ResultField("Error", failure!));
            fields.Add(new ResultField("Next", next));
            return new(null, false, new ProductError("minecraft.loader.invalid", failure!, next));
        }

        fields.Add(new ResultField(
            "Loader",
            loader is null ? "vanilla" : $"{LoaderName(loader.Uid)} {loader.Version}"));
        return new(loader, true);
    }

    private static string PlayLoaderNext(PlayInput input, string version, string loader) =>
        $"rl minecraft play {input.Name ?? "Main"} --game-version {version} "
        + $"--loader {loader} --loader-version VERSION --yes";

    private async Task<string?> RecommendedVersionAsync(CancellationToken ct)
    {
        if (versionCatalog is null)
            return null;

        IReadOnlyList<MinecraftVersionInfo> versions;
        try
        {
            versions = await versionCatalog().ListVersionsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }

        // The catalog marks its recommendation; a source that carries none falls back to the newest
        // supported release, and only then to the newest supported entry. The version is never
        // invented locally.
        var recommended = versions.FirstOrDefault(version => version.Recommended && version.Supported)
            ?? versions.FirstOrDefault(version =>
                version.Supported
                && string.Equals(version.ReleaseType, "release", StringComparison.OrdinalIgnoreCase))
            ?? versions.FirstOrDefault(version => version.Supported);
        return recommended?.Version;
    }

    /// <summary>Decides download consent. An explicit source list and <c>--yes</c> are consent;
    /// otherwise the declared hosts and planned bytes are shown on a terminal and confirmed. A
    /// non-interactive run fails with the exact rerun command instead of granting reach.</summary>
    private async Task<(string? Sources, ProductError? Error)> ResolvePlaySourceConsentAsync(
        PlayInput input,
        MinecraftInstance instance,
        IExecutionContext context,
        List<ResultField> fields,
        CancellationToken ct)
    {
        if (input.AllowSources is not null)
            return (input.AllowSources, null);
        if (input.Yes)
            return ("all", null);
        var demoFlags = input.Demo
            ? "--demo"
                + (string.IsNullOrWhiteSpace(input.OfflineName)
                    ? string.Empty
                    : $" --offline-name {input.OfflineName}")
                + " "
            : string.Empty;
        var rerunFlags = demoFlags + "--allow-sources all --allow-launch";
        if (!CanPrompt(context))
        {
            const string message = "Downloads need consent; pass --allow-sources or --yes.";
            var next = PlayCommandFor(instance, rerunFlags);
            fields.Add(new ResultField("Error", message));
            fields.Add(new ResultField("Next", next));
            return (null, new ProductError("minecraft.sources", message, next));
        }

        if (reconciliation is null)
        {
            const string message = "Install is not available in this build.";
            fields.Add(new ResultField("Error", message));
            return (null, new ProductError("minecraft.install-unavailable", message));
        }

        ReconciliationPlan plan;
        try
        {
            plan = await reconciliation.PlanAsync(
                new ReconciliationTarget(instance.Id, MinecraftPlugin.Kind), ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var message = $"The install plan could not be read: {exception.Message}";
            var next = PlayCommandFor(instance, rerunFlags);
            fields.Add(new ResultField("Error", message));
            fields.Add(new ResultField("Next", next));
            return (null, new ProductError("minecraft.install-plan", message, next));
        }

        var hosts = (plan.ReachedSources ?? plan.Sources)
            .Select(source => source.Prefix)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var origin = hosts.Length == 0 ? "no outside hosts" : string.Join(", ", hosts);
        var size = plan.NetworkBytes > 0
            ? $" ({plan.NetworkBytes} bytes)"
            : string.Empty;
        var confirmed = await AskYesAsync(
            context,
            $"Install {instance.DisplayName} from {origin}{size}?",
            ct).ConfigureAwait(false);
        if (confirmed == true)
            return ("all", null);

        const string declined = "Downloads were not approved.";
        var rerun = PlayCommandFor(instance, rerunFlags);
        fields.Add(new ResultField("Error", declined));
        fields.Add(new ResultField("Next", rerun));
        return (null, new ProductError("minecraft.consent-declined", declined, rerun));
    }

    private async Task<bool?> AskYesAsync(
        IExecutionContext context,
        string question,
        CancellationToken ct)
    {
        if (!CanPrompt(context))
            return null;
        try
        {
            return await context.Prompt.ConfirmAsync(question, false, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // No usable prompt surface is the same as no terminal: fall back to the explicit
            // non-interactive failure instead of blocking or pretending consent.
            return null;
        }
    }

    private async Task<string?> TryAskAsync(
        IExecutionContext context,
        string label,
        string? defaultValue,
        CancellationToken ct)
    {
        if (!CanPrompt(context))
            return null;
        try
        {
            return await context.Prompt.AskAsync(label, defaultValue, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    private static string PlayCommandFor(MinecraftInstance instance, string flags) =>
        $"rl minecraft play {instance.Id} {flags}";

    /// <summary>The launch argument vector as one bounded display string. The tokens are opaque
    /// area/secret references until the supervisor resolves them, so this is a preview of the
    /// argument shape, not a copy-pasteable shell command.</summary>
    private static string PreviewArguments(IReadOnlyList<string> arguments)
    {
        const int max = 4096;
        var text = string.Join(' ', arguments);
        if (text.Length <= max)
            return text;
        return text[..max] + $" … ({arguments.Count} arguments)";
    }

    private async Task<ProductCommandResult> ListAsync(
        InstanceListInput input,
        CancellationToken ct)
    {
        var selected = await instances.SelectedAsync(ct);
        var all = await instances.ListAsync(ct);
        all = FilterGroup(all, input.Group);
        var data = new LauncherInstanceList(
            all.Select(instance => Instance(instance, instance.Id == selected?.Id)).ToArray(),
            selected?.Id);
        if (all.Count == 0)
            return new ProductCommandResult(
                true, [new ResultField("Instances", "none")], data);

        var fields = all.Select(instance => new ResultField(
            instance.Id,
            $"{instance.DisplayName} — Minecraft {instance.GameVersion}"
            + (instance.Loader is null
                ? string.Empty
                : $" + {LoaderName(instance.Loader.Uid)} {instance.Loader.Version}")
            + (instance.Group is null ? string.Empty : $" [{instance.Group}]")
            + (instance.Id == selected?.Id ? " (selected)" : string.Empty)))
            .ToArray();
        // A drawing surface scans instances as one compact table: a lit dot marks the selected
        // instance and lights its name to match, the loader cell is coloured by family, and the
        // canonical id trails muted -- the at-a-glance shape an instance list wants. The flat fields
        // stay the machine and plain truth; nothing is drawn under --json, where icons are unwired.
        if (icons is null)
            return new ProductCommandResult(true, fields, data);

        var rows = all
            .OrderByDescending(instance => instance.Id == selected?.Id)
            .ThenBy(instance => instance.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(instance => InstanceRow(instance, instance.Id == selected?.Id))
            .ToList();
        var view = ProductPresentation.Table(
            "Instances", [" ", "Name", "Group", "Minecraft", "Loader", "State", "Id"], rows);
        return new RichProductResult(true, fields, view, data);
    }

    private static IReadOnlyList<MinecraftInstance> FilterGroup(
        IReadOnlyList<MinecraftInstance> instances,
        string? group)
    {
        if (group is null)
            return instances;
        var name = group.Trim();
        if (name.Length == 0)
            return instances.Where(instance => instance.Group is null).ToArray();
        return instances
            .Where(instance => string.Equals(instance.Group, name, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private async Task<ProductCommandResult> GroupListAsync(CancellationToken ct)
    {
        var all = await instances.ListAsync(ct);
        var groups = all
            .Where(instance => instance.Group is not null)
            .GroupBy(instance => instance.Group!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MinecraftInstanceGroupView(group.Key, group.Count()))
            .ToArray();
        var ungrouped = all.Count(instance => instance.Group is null);
        var payload = new MinecraftInstanceGroupList(groups, ungrouped);
        if (all.Count == 0)
            return ProductCommandResult.Success("Groups", "no instances")
                with { Payload = payload };

        var fields = groups.Select(group => new ResultField(
            group.Name, $"{group.Count} instance{(group.Count == 1 ? string.Empty : "s")}"))
            .ToList();
        fields.Add(new ResultField(
            "Ungrouped", $"{ungrouped} instance{(ungrouped == 1 ? string.Empty : "s")}"));
        var view = ProductPresentation.Table(
            "Instance groups",
            ["Group", "Instances"],
            groups.Select(group => new[]
            {
                ProductPresentation.Cell(group.Name, Emphasis.Accent),
                ProductPresentation.Cell(group.Count.ToString()),
            }).Append(new[]
            {
                ProductPresentation.Cell("Ungrouped", Emphasis.Muted),
                ProductPresentation.Cell(ungrouped.ToString(), Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view, payload);
    }

    private async Task<ProductCommandResult> GroupAssignAsync(
        InstanceGroupAssignInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var updated = await instances.SetOrganizationAsync(
            instance.Id, input.Group, instance.Notes, ct);
        var selected = updated.Id == (await instances.SelectedAsync(ct))?.Id;
        var fields = new[]
        {
            new ResultField("Instance", updated.Id),
            new ResultField("Group", updated.Group ?? "ungrouped"),
            new ResultField("Notes", updated.Notes ?? "none"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Instance group", fields),
            Instance(updated, selected));
    }

    private async Task<ProductCommandResult> GroupRenameAsync(
        InstanceGroupRenameInput input,
        CancellationToken ct)
    {
        var from = MinecraftInstanceRules.Group(input.From, nameof(input.From))
            ?? throw new ArgumentException("The old group name is empty.", nameof(input.From));
        var to = MinecraftInstanceRules.Group(input.To, nameof(input.To))
            ?? throw new ArgumentException(
                "The new group name is empty; use 'instance group assign INSTANCE \"\"' to clear a group.",
                nameof(input.To));

        var moved = 0;
        foreach (var instance in await instances.ListAsync(ct))
        {
            if (!string.Equals(instance.Group, from, StringComparison.OrdinalIgnoreCase))
                continue;
            await instances.SetOrganizationAsync(instance.Id, to, instance.Notes, ct);
            moved++;
        }

        var fields = new[]
        {
            new ResultField("From", from),
            new ResultField("To", to),
            new ResultField("Instances", moved.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Group renamed or merged", fields),
            new MinecraftInstanceGroupRenameView(from, to, moved));
    }

    private async Task<ProductCommandResult> NoteSetAsync(
        InstanceNoteSetInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var updated = await instances.SetOrganizationAsync(
            instance.Id, instance.Group, input.Text, ct);
        var selected = updated.Id == (await instances.SelectedAsync(ct))?.Id;
        var fields = new[]
        {
            new ResultField("Instance", updated.Id),
            new ResultField("Notes", updated.Notes ?? "none"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Instance note", fields),
            Instance(updated, selected));
    }

    private async Task<ProductCommandResult> NoteClearAsync(
        InstanceNoteClearInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var updated = await instances.SetOrganizationAsync(
            instance.Id, instance.Group, notes: null, ct: ct);
        var selected = updated.Id == (await instances.SelectedAsync(ct))?.Id;
        var fields = new[]
        {
            new ResultField("Instance", updated.Id),
            new ResultField("Notes", "none"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Instance note cleared", fields),
            Instance(updated, selected));
    }

    private async Task<ProductCommandResult> ShowAsync(string id, CancellationToken ct)
    {
        var instance = await instances.GetAsync(id, ct)
            ?? throw new MinecraftInstanceNotFoundException(id);
        var selected = instance.Id == (await instances.SelectedAsync(ct))?.Id;
        var flat = Result(instance, selected);
        if (icons is null)
            return flat;

        var view = new PresentationView([new CardsSection([CardOf(instance, selected)])]);
        return new RichProductResult(
            true, flat.Fields, view, Instance(instance, selected));
    }

    // A card frames the instance's icon beside its full detail -- the same field set the flat show
    // result carries, so a framed show reads as richly as the plain one rather than as a four-field
    // stub. The icon is the modpack's own when a pack was imported, else a brand-tinted procedural
    // block; a caption gives the icon its own sub-panel beside the detail, and the fallback seed
    // keeps a card illustrated even if the file is later removed under the surface.
    private PresentedCard CardOf(MinecraftInstance instance, bool selected)
    {
        var image = new ImageRef(ImageRole.Icon, icons!.Ensure(instance))
        {
            FallbackSeed = instance.Id,
            Caption = "Icon",
        };
        return new PresentedCard(
            instance.DisplayName, image, InstanceDetailFields(instance, selected))
        {
            TitleEmphasis = selected ? Emphasis.Positive : Emphasis.Neutral,
        };
    }

    // The instance's full detail as coloured fields, mirroring the flat show result: the loader by
    // family, the selected flag lit when set. The name lives in the card title, so it is not
    // repeated as a field.
    private static IReadOnlyList<PresentedField> InstanceDetailFields(
        MinecraftInstance instance, bool selected) =>
    [
        PresentedField.Of("Id", instance.Id, Emphasis.Muted),
        PresentedField.Of("Group", instance.Group ?? "ungrouped",
            instance.Group is null ? Emphasis.Muted : Emphasis.Accent),
        PresentedField.Of("Minecraft", instance.GameVersion),
        instance.Loader is null
            ? PresentedField.Of("Loader", "vanilla", Emphasis.Muted)
            : PresentedField.Of(
                "Loader",
                $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}",
                LoaderEmphasis(instance.Loader.Uid)),
        PresentedField.Of("Java", JavaSummary(instance.Java)),
        PresentedField.Of(
            "Installed",
            instance.Install.ActiveSeal is null
                ? instance.Install.PendingSeal is null ? "no" : "pending"
                : instance.Install.PendingSeal is null ? "yes" : "yes; update pending",
            instance.Install.ActiveSeal is null ? Emphasis.Muted : Emphasis.Positive),
        PresentedField.Of("Account", instance.SelectedAccountId ?? "global default"),
        PresentedField.Of("Pack", PackSummary(instance)),
        PresentedField.Of("Components", ComponentsSummary(instance)),
        PresentedField.Of("Storage", instance.StorageRoot, Emphasis.Muted),
        PresentedField.Of("Memory",
            $"{instance.Launch.MinimumMemoryMiB}-{instance.Launch.MaximumMemoryMiB} MiB"),
        PresentedField.Of("Window", WindowSummary(instance.Launch)),
        PresentedField.Of("Server", ServerSummary(instance.Launch)),
        PresentedField.Of("Quick Play world", QuickPlaySummary(instance.Launch)),
        PresentedField.Of("JVM args", JvmArgsSummary(instance.Launch)),
        PresentedField.Of("Environment", EnvironmentSummary(instance.Launch)),
        PresentedField.Of("Pre-launch", instance.Launch.PreLaunchCommand ?? "none"),
        PresentedField.Of("Post-exit", instance.Launch.PostExitCommand ?? "none"),
        PresentedField.Of("Notes", instance.Notes ?? "none", Emphasis.Muted),
        PresentedField.Of(
            "Selected", selected ? "yes" : "no", selected ? Emphasis.Positive : Emphasis.Muted),
    ];

    // One instance as a table row: a lit dot for the selected instance, its name lit to match, the
    // Minecraft version, a loader cell coloured by family, and the canonical id trailing muted. The
    // unselected marker is a blank cell, so only the current instance carries the dot.
    private static IReadOnlyList<PresentedValue> InstanceRow(
        MinecraftInstance instance, bool selected) =>
    [
        ProductPresentation.Cell(selected ? "\u25cf" : " ", Emphasis.Positive),
        ProductPresentation.Cell(
            instance.DisplayName, selected ? Emphasis.Positive : Emphasis.Neutral),
        instance.Group is null
            ? ProductPresentation.Cell("—", Emphasis.Muted)
            : ProductPresentation.Cell(instance.Group, Emphasis.Accent),
        ProductPresentation.Cell(instance.GameVersion),
        instance.Loader is null
            ? ProductPresentation.Cell("vanilla", Emphasis.Muted)
            : ProductPresentation.Cell(
                $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}",
                LoaderEmphasis(instance.Loader.Uid)),
        ProductPresentation.Cell(
            instance.Install.ActiveSeal is null
                ? instance.Install.PendingSeal is null ? "not installed" : "pending"
                : "installed",
            instance.Install.ActiveSeal is null ? Emphasis.Warning : Emphasis.Positive),
        ProductPresentation.Cell(instance.Id, Emphasis.Muted),
    ];

    // Colour a loader by family so a list of mixed instances tells them apart at a glance: Fabric
    // reads informational aqua, Quilt positive green, Forge accented gold, NeoForge a warning amber,
    // LiteLoader aqua; any other pinned loader stays accented rather than mislabelled.
    private static Emphasis LoaderEmphasis(string uid) => uid switch
    {
        WellKnownUids.Fabric => Emphasis.Info,
        WellKnownUids.Quilt => Emphasis.Positive,
        WellKnownUids.Forge => Emphasis.Accent,
        WellKnownUids.NeoForge => Emphasis.Warning,
        WellKnownUids.LiteLoader => Emphasis.Info,
        _ => Emphasis.Accent,
    };

    private async Task<ProductCommandResult> DeleteAsync(
        InstanceDeleteInput input,
        CancellationToken ct)
    {
        // Resolve first so a mistyped name reports the missing instance rather than nagging for
        // --yes on a deletion that could never land; the confirmation gate then guards a real one.
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        if (!input.Confirmed)
        {
            const string message = "Instance deletion requires --yes.";
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", "minecraft.delete-consent"),
                    new ResultField("Error", message),
                ],
                new MinecraftInstanceDeleteView(instance.Id, Removed: false))
            {
                Error = new ProductError("minecraft.delete-consent", message),
            };
        }
        await instances.DeleteAsync(instance.Id, ct);
        icons?.Remove(instance.Id);
        if (deleteStorage is not null)
        {
            try
            {
                await deleteStorage(instance, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var message = $"Storage cleanup failed: {exception.Message}";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance.Id),
                    new ResultField("Status", "removed from the launcher"),
                    new ResultField("Error", message),
                ],
                new MinecraftInstanceDeleteView(instance.Id, Removed: false))
                {
                    Error = new ProductError("minecraft.storage-cleanup", message),
                };
            }
        }
        return new ProductCommandResult(
            true,
            [new ResultField("Deleted", instance.Id)],
            new MinecraftInstanceDeleteView(instance.Id, Removed: true));
    }

    private async Task<ProductCommandResult> RenameAsync(
        InstanceRenameInput input,
        CancellationToken ct)
    {
        var renamed = await instances.RenameAsync(input.Instance, input.Name, ct);
        var selected = renamed.Id == (await instances.SelectedAsync(ct))?.Id;
        return Result(renamed, selected);
    }

    private async Task<ProductCommandResult> SetVersionAsync(
        InstanceSetVersionInput input,
        CancellationToken ct)
    {
        if (input.Vanilla && input.Loader is not null)
            return ProductCommandResult.Failure(
                "Choose either --vanilla or --loader, not both.");
        if (input.Vanilla && input.LoaderVersion is not null)
            return ProductCommandResult.Failure(
                "--vanilla does not take --loader-version.");

        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        MinecraftLoader? loader;
        if (input.Vanilla)
        {
            loader = null;
        }
        else if (input.Loader is not null)
        {
            if (!TryLoader(
                    input.Loader.Value.ToString(),
                    input.LoaderVersion,
                    out loader,
                    out var failure))
                return ProductCommandResult.Failure(failure!);
        }
        else
        {
            if (input.LoaderVersion is not null)
                return ProductCommandResult.Failure(
                    "--loader-version requires a --loader (or use --vanilla).");
            loader = instance.Loader;
        }

        var updated = await instances.SetVersionAsync(
            instance.Id, input.Version, loader, ct);
        var selected = updated.Id == (await instances.SelectedAsync(ct))?.Id;
        return Result(updated, selected);
    }

    /// <summary>The Java policy a create flag names, or null when the per-game default should be
    /// inherited. The flag accepts the same three shapes as <c>java select</c>.</summary>
    private static bool TryCreatedJava(
        string? value, out MinecraftJavaPolicy? policy, out string? failure)
    {
        policy = null;
        failure = null;
        if (value is null)
            return true;
        var token = value.Trim();
        if (string.Equals(token, "automatic", StringComparison.OrdinalIgnoreCase))
        {
            policy = new MinecraftJavaPolicy(MinecraftJavaMode.Automatic);
            return true;
        }
        if (string.Equals(token, "managed", StringComparison.OrdinalIgnoreCase))
        {
            policy = new MinecraftJavaPolicy(MinecraftJavaMode.Managed);
            return true;
        }
        if (Path.IsPathFullyQualified(token))
        {
            policy = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, Target: token);
            return true;
        }
        failure = "--java must be automatic, managed, or an absolute Java executable.";
        return false;
    }

    /// <summary>Moves a modded instance to the newest loader release compatible with its pinned
    /// Minecraft version, or to an exact version a person names. Only the loader pin changes: the
    /// game version and user data stay put, and the cleared seal is the honest statement that the
    /// install must converge again before the next launch.</summary>
    private async Task<ProductCommandResult> UpdateLoaderAsync(
        InstanceUpdateLoaderInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        if (instance.Loader is not { } loader)
        {
            const string message =
                "This instance is vanilla. Add a loader with 'instance set-version --loader'.";
            var next = $"rl minecraft instance set-version {instance.Id} --game-version "
                + $"{instance.GameVersion} --loader fabric --loader-version VERSION";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance.Id),
                new ResultField("Error code", "minecraft.loader.none"),
                new ResultField("Error", message),
                new ResultField("Next", next),
            ])
            {
                Error = new ProductError("minecraft.loader.none", message, next),
            };
        }

        var family = LoaderToken(loader.Uid);
        if (family is null)
        {
            var message = $"Loader '{loader.Uid}' is not a family this launcher updates.";
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instance.Id),
                new ResultField("Error code", "minecraft.loader.unsupported"),
                new ResultField("Error", message),
            ])
            {
                Error = new ProductError("minecraft.loader.unsupported", message),
            };
        }

        var version = input.LoaderVersion?.Trim();
        if (string.IsNullOrEmpty(version))
        {
            var catalog = versionCatalog?.Invoke();
            if (catalog is null)
            {
                const string message =
                    "The version catalog is not available in this build, so the newest "
                    + "compatible loader cannot be resolved.";
                var next =
                    $"rl minecraft instance update-loader {instance.Id} --loader-version VERSION";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance.Id),
                    new ResultField("Error code", "minecraft.loader.catalog-unavailable"),
                    new ResultField("Error", message),
                    new ResultField("Next", next),
                ])
                {
                    Error = new ProductError("minecraft.loader.catalog-unavailable", message, next),
                };
            }

            try
            {
                var releases = await catalog.ListLoaderVersionsAsync(
                    family, instance.GameVersion, ct);
                version = releases
                    .Where(release => release.Loader.Supported)
                    .Select(release => release.Loader.Version)
                    .FirstOrDefault();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var message = $"The version catalog could not be read: {exception.Message}";
                const string next = "rl minecraft version refresh --allow-sources all";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance.Id),
                    new ResultField("Error code", "minecraft.loader.catalog-unavailable"),
                    new ResultField("Error", message),
                    new ResultField("Next", next),
                ])
                {
                    Error = new ProductError("minecraft.loader.catalog-unavailable", message, next),
                };
            }

            if (string.IsNullOrEmpty(version))
            {
                var message =
                    $"No supported {family} release declares compatibility with Minecraft "
                    + $"{instance.GameVersion}.";
                var next = $"rl minecraft instance update-loader {instance.Id} "
                    + "--loader-version VERSION";
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance.Id),
                    new ResultField("Error code", "minecraft.loader.no-release"),
                    new ResultField("Error", message),
                    new ResultField("Next", next),
                ])
                {
                    Error = new ProductError("minecraft.loader.no-release", message, next),
                };
            }
        }

        if (string.Equals(loader.Version, version, StringComparison.Ordinal))
        {
            return new ProductCommandResult(true,
            [
                new ResultField("Instance", instance.Id),
                new ResultField("Loader", $"{LoaderName(loader.Uid)} {loader.Version}"),
                new ResultField("Status", "already up to date"),
            ]);
        }

        var updated = await instances.SetVersionAsync(
            instance.Id,
            instance.GameVersion,
            new MinecraftLoader(loader.Uid, version),
            ct);
        var selected = updated.Id == (await instances.SelectedAsync(ct))?.Id;
        return new ProductCommandResult(true,
        [
            new ResultField("Instance", updated.Id),
            new ResultField("Loader", $"{LoaderName(loader.Uid)} {version}"),
            new ResultField("Previous", loader.Version),
            new ResultField("Updated", version),
            new ResultField(
                "Install",
                $"rl minecraft instance install {updated.Id} --allow-sources all"),
            new ResultField("Status", "seal reset; install before launch"),
        ], Instance(updated, selected));
    }

    /// <summary>The lowercase family token the version catalog uses, or null for a loader this
    /// surface does not name.</summary>
    private static string? LoaderToken(string uid) => uid switch
    {
        WellKnownUids.Fabric => "fabric",
        WellKnownUids.Quilt => "quilt",
        WellKnownUids.Forge => "forge",
        WellKnownUids.NeoForge => "neoforge",
        WellKnownUids.LiteLoader => "liteloader",
        _ => null,
    };

    internal async Task<ProductCommandResult> ConfigureAsync(
        InstanceConfigureInput input,
        CancellationToken ct)
    {
        if (input.Fullscreen && input.Windowed)
            return ProductCommandResult.Failure(
                "Choose either --fullscreen or --windowed, not both.");
        if (input.Port is < 0 or > ushort.MaxValue)
            return ProductCommandResult.Failure(
                $"--port must be between 0 and {ushort.MaxValue}.");

        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var current = instance.Launch;
        var (serverAddress, serverPort) = ResolveServer(input, current);
        var quickPlayWorld = MapHook(input.QuickPlayWorld, current.QuickPlayWorld);
        // The two join modes are one choice. Naming one explicitly clears the other rather than
        // leaving a settled record the registry would refuse.
        if (input.QuickPlayWorld is not null && quickPlayWorld is not null)
        {
            serverAddress = null;
            serverPort = null;
        }
        else if (input.Server is not null && !string.IsNullOrWhiteSpace(serverAddress))
        {
            quickPlayWorld = null;
        }

        var extraJvmArguments = input.JvmArgs is null
            ? current.ExtraJvmArguments
            : input.JvmArgs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyDictionary<string, string> environment;
        if (input.Env is null)
            environment = current.EnvironmentVariables;
        else if (!TryParseEnvironment(input.Env, out environment, out var envError))
            return ProductCommandResult.Failure(envError);

        // A read-modify-write: each omitted knob keeps the current value, so configuring one setting
        // never resets another. The registry validates the whole settled record before it writes.
        var settings = current with
        {
            MinimumMemoryMiB = input.MinMemoryMiB ?? current.MinimumMemoryMiB,
            MaximumMemoryMiB = input.MaxMemoryMiB ?? current.MaximumMemoryMiB,
            Width = input.Width ?? current.Width,
            Height = input.Height ?? current.Height,
            ServerAddress = serverAddress,
            ServerPort = serverPort,
            QuickPlayWorld = quickPlayWorld,
            // Neither flag leaves the current mode; the two are mutually exclusive above.
            Fullscreen = input.Fullscreen || (!input.Windowed && current.Fullscreen),
            ExtraJvmArguments = extraJvmArguments,
            EnvironmentVariables = environment,
            PreLaunchCommand = MapHook(input.PreLaunch, current.PreLaunchCommand),
            PostExitCommand = MapHook(input.PostExit, current.PostExitCommand),
        };

        var group = input.Group is null
            ? instance.Group
            : MinecraftInstanceRules.Group(input.Group, nameof(input.Group));
        var notes = input.Notes is null
            ? instance.Notes
            : MinecraftInstanceRules.Notes(input.Notes, nameof(input.Notes));

        var updated = await instances.SetLaunchAsync(instance.Id, settings, ct);
        updated = await instances.SetOrganizationAsync(updated.Id, group, notes, ct);
        return Result(updated, updated.Id == (await instances.SelectedAsync(ct))?.Id);
    }

    /// <summary>The stored hook after applying a configure flag: an omitted flag (null) keeps the
    /// current command, an empty or whitespace value clears it (mirroring <c>--server</c>), and any
    /// other value is stored trimmed.</summary>
    private static string? MapHook(string? input, string? current) =>
        input is null ? current
        : string.IsNullOrWhiteSpace(input) ? null
        : input.Trim();

    /// <summary>Parses the comma-separated <c>NAME=VALUE</c> list from <c>--env</c> into a variable
    /// map, or reports the first malformed pair. An empty spec is a valid empty map (a clear). The
    /// registry still validates the settled names and values before writing; this only turns the
    /// wire string into pairs and rejects a pair with no <c>=</c> or an empty name, since the CLI has
    /// no repeatable option to express them individually.</summary>
    private static bool TryParseEnvironment(
        string spec, out IReadOnlyDictionary<string, string> environment, out string error)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                environment = map;
                error = $"Environment entry '{pair}' must be NAME=VALUE with a non-empty name.";
                return false;
            }
            map[pair[..separator]] = pair[(separator + 1)..];
        }
        environment = map;
        error = string.Empty;
        return true;
    }

    /// <summary>The auto-join address and port after applying the configure input. A null
    /// <c>--server</c> was not mentioned, so the current address stays and only an explicit
    /// <c>--port</c> moves; an empty <c>--server</c> clears the auto-join entirely, port included; a
    /// new address takes the given port or none.</summary>
    private static (string? Address, ushort? Port) ResolveServer(
        InstanceConfigureInput input, MinecraftLaunchSettings current)
    {
        if (input.Server is null)
            return (current.ServerAddress, input.Port is { } kept ? (ushort)kept : current.ServerPort);
        if (input.Server.Length == 0)
            return (null, null);
        return (input.Server, input.Port is { } port ? (ushort)port : null);
    }

    private async Task<ProductCommandResult> PlanAsync(
        InstancePlanInput input,
        CancellationToken ct)
    {
        // Resolve first: reconciliation would otherwise materialize a target from the bare id and
        // report a cryptic missing-component error, so a mistyped instance must fail as one here.
        var subject = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var plan = await reconciliation!.PlanAsync(
            new ReconciliationTarget(subject.Id, MinecraftPlugin.Kind), ct);
        var fields = new List<ResultField>
        {
            new("Instance", plan.Subject.Id),
            new("Stages", plan.Stages.Count.ToString()),
            new("Payload", $"{plan.Stages.Sum(stage => stage.PayloadBytes)} bytes"),
        };
        if (plan.NetworkBytes > 0)
            fields.Add(new ResultField("Download", $"{plan.NetworkBytes} bytes"));
        foreach (var source in plan.ReachedSources ?? plan.Sources)
            fields.Add(new ResultField($"Reach ({source.Kind})", source.Prefix));
        foreach (var stage in plan.Stages)
            fields.Add(new ResultField(
                $"Stage {stage.Stage}",
                stage.RefusalCodes.Count == 0
                    ? stage.Consent
                    : $"REFUSED: {string.Join(", ", stage.RefusalCodes)}"));
        return new ProductCommandResult(
            true,
            fields,
            new LauncherInstallPlanView(
                plan.Subject.Id,
                plan.Stages.Count,
                plan.Stages.Sum(stage => stage.PayloadBytes),
                plan.NetworkBytes,
                (plan.ReachedSources ?? plan.Sources)
                    .Select(source => new LauncherSourceView(
                        source.Kind, source.Prefix, source.Purpose))
                    .ToArray(),
                plan.Stages.Select(stage => new LauncherPlanStageView(
                    stage.Stage,
                    stage.Steps,
                    stage.PayloadBytes,
                    stage.Irreversible,
                    stage.Consent,
                    stage.RefusalCodes)).ToArray()));
    }

    private async Task<ProductCommandResult> ApplyAsync(
        string instance,
        string? allowedSources,
        bool repair,
        bool demo,
        CancellationToken ct)
    {
        // Resolve first so install/repair on a mistyped name fails as a missing instance rather than
        // letting reconciliation materialize a phantom target keyed by the raw id.
        var subject = await instances.GetAsync(instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(instance);
        instance = subject.Id;
        if (!demo
            && !MinecraftLicense.Owns(
                accountSessions,
                await MinecraftLicense.AccountForAsync(accounts, subject, ct).ConfigureAwait(false)))
        {
            return MinecraftLicense.Refusal(allowDemo: true);
        }
        if (store is not null)
            await MinecraftInstallSeal.BeginAsync(store, instance, ct).ConfigureAwait(false);
        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            SourceConsent.Parse(allowedSources),
            []);
        var operationId = StableOperationId(repair ? "repair" : "install", instance);
        var operationResult = repair
            ? await reconciliationOperations!.RepairAsync(operationId, request, ct)
            : await reconciliationOperations!.InstallAsync(operationId, request, ct);
        // A failed or recovery-required apply still carries its applied/skipped/failed detail; render
        // it so the operator sees exactly which steps did or did not land, not just a status.
        if (operationResult.Value is not { } result)
            return OperationFailure(operationResult);

        var fields = new List<ResultField>
        {
            new("Operation", operationResult.OperationId),
            new("Status", operationResult.Status.ToString()),
            new("Instance", result.Subject.Id),
            new("Outcome", result.Outcome.ToString()),
            new("Applied", result.Applied.ToString()),
            new("Skipped", result.Skipped.ToString()),
        };
        if (result.UnconsentedSources.Count > 0)
        {
            fields.Add(new ResultField(
                "Not consented", string.Join(", ", result.UnconsentedSources)));
            fields.Add(new ResultField(
                "Next",
                repair
                    ? $"rl minecraft instance repair {result.Subject.Id} --allow-sources all"
                    : $"rl minecraft instance install {result.Subject.Id} --allow-sources all"));
        }
        if (result.DeclinedStages.Count > 0)
            fields.Add(new ResultField(
                "Not approved", string.Join(", ", result.DeclinedStages)));
        if (result.Failed.Count > 0)
            fields.Add(new ResultField(
                "Failed",
                string.Join("; ", result.Failed.Select(failure =>
                    $"{failure.Step.Value}: {failure.Code}"))));
        var succeeded = result.Succeeded && operationResult.IsSuccess;
        ProductError? deploymentError = null;
        if (succeeded && deployment is not null)
        {
            try
            {
                var plan = await deployment.PlanAsync(
                        result.Subject.Id, ContentDeploymentMethods.Copy, ct)
                    .ConfigureAwait(false);
                await deployment.ApplyAsync(
                    new ContentDeploymentRequest(
                        result.Subject.Id,
                        Confirmed: true,
                        Method: ContentDeploymentMethods.Copy,
                        ExpectedPlanHash: plan.PlanHash),
                    progress: null,
                    ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                succeeded = false;
                fields.Add(new ResultField("Stage", "file deployment"));
                fields.Add(new ResultField("Error", exception.Message));
                deploymentError = new ProductError("minecraft.deployment", exception.Message);
            }
        }
        if (succeeded && store is not null)
            await MinecraftInstallSeal.StampAsync(store, result.Subject.Id, ct).ConfigureAwait(false);
        ProductError? failure = null;
        if (!succeeded)
        {
            failure = deploymentError
                ?? (!operationResult.IsSuccess
                    ? FirstOperationError(operationResult.Diagnostics)
                    : null);
            if (failure is null && result.UnconsentedSources.Count > 0)
            {
                failure = new ProductError(
                    "minecraft.sources",
                    "One or more download sources were not consented.",
                    repair
                        ? $"rl minecraft instance repair {result.Subject.Id} --allow-sources all"
                        : $"rl minecraft instance install {result.Subject.Id} --allow-sources all");
            }
            else if (failure is null && result.DeclinedStages.Count > 0)
            {
                failure = new ProductError(
                    "minecraft.consent-declined",
                    "One or more installation stages were not approved.");
            }
            else if (failure is null && result.Failed.Count > 0)
            {
                failure = new ProductError(
                    "minecraft.install-failed",
                    $"The {(repair ? "repair" : "install")} failed: "
                    + string.Join(
                        "; ",
                        result.Failed.Select(item => $"{item.Step.Value}: {item.Code}")));
            }
            if (failure is null)
            {
                failure = new ProductError(
                    "minecraft.install-failed",
                    $"The {(repair ? "repair" : "install")} did not succeed ({result.Status}).");
            }
        }
        return new ProductCommandResult(
            succeeded,
            fields,
            new LauncherInstallResult(
                operationResult.OperationId,
                operationResult.Status.ToString(),
                result.Subject.Id,
                result.Outcome.ToString(),
                result.Applied,
                result.Skipped,
                succeeded,
                result.Failed.Select(item => new LauncherFailureView(
                    item.Step.Value, item.Code)).ToArray(),
                result.DeclinedStages,
                result.Recovered.Select(recovery => new LauncherRecoveryView(
                    recovery.Step.Value,
                    recovery.Case.ToString(),
                    recovery.Targets)).ToArray(),
                result.UnconsentedSources))
        {
            Error = failure,
        };
    }

    private static ProductCommandResult BackgroundRefusal(bool demo) =>
        ProductCommandResult.Failed(new ProductError(
            "minecraft.background-unavailable",
            demo
                ? "A demo install cannot run in the background. Background operations are not "
                    + "available in this build."
                : "Background operations are not available in this build."));

    private static string StableOperationId(string operation, string instance) =>
        $"instance:{operation}:{instance}";

    /// <summary>Builds the guided-play payload even when no account or instance was resolved yet.</summary>
    private static LauncherPlayView PlayPayload(
        Account? account,
        MinecraftInstance? instance,
        string? next = null,
        string? install = null,
        string? launch = null,
        LauncherLaunchResult? launchResult = null) =>
        new(
            account?.Id ?? string.Empty,
            account?.Username ?? string.Empty,
            account?.Provider ?? string.Empty,
            instance?.Id ?? string.Empty,
            instance?.GameVersion ?? string.Empty,
            Loader(instance?.Loader))
        {
            Install = install ?? "not-needed",
            Launch = launch ?? "not-started",
            LaunchResult = launchResult,
            Next = next,
        };

    /// <summary>Adds the typed refusal payload to a launch refusal without changing its fields.</summary>
    private static ProductCommandResult WithLaunchRefusal(
        ProductCommandResult result,
        string instanceId,
        IReadOnlyList<string>? warnings = null)
    {
        var error = result.Error
            ?? new ProductError("minecraft.launch-failed", "The Minecraft launch was refused.");
        return result with
        {
            Error = error,
            Payload = new MinecraftLaunchRefusalView(
                instanceId,
                error.Code,
                error.Message,
                error.Next,
                warnings?.ToArray() ?? []),
        };
    }

    /// <summary>Keeps the launch gate's warnings on a refusal that a policy check produced.</summary>
    private static ProductCommandResult WithWarnings(
        ProductCommandResult result,
        IReadOnlyList<string> warnings) =>
        warnings.Count == 0
            ? result
            : result with
            {
                Fields =
                [
                    .. warnings.Select(warning => new ResultField("Warning", warning)),
                    .. result.Fields,
                ],
            };

    private static ProductError? FirstOperationError(
        IReadOnlyList<OperationDiagnostic> diagnostics) =>
        diagnostics
            .Where(diagnostic => diagnostic.Severity == OperationDiagnosticSeverity.Error)
            .Select(diagnostic => new ProductError(
                diagnostic.Code,
                diagnostic.Item is null
                    ? diagnostic.Message
                    : $"{diagnostic.Message} ({diagnostic.Item})"))
            .FirstOrDefault();

    private static ProductCommandResult OperationFailure<T>(OperationResult<T> result)
    {
        var fields = new List<ResultField>
        {
            new("Operation", result.OperationId),
            new("Status", result.Status.ToString()),
        };
        fields.AddRange(result.Diagnostics.Select(diagnostic =>
            new ResultField("Error", diagnostic.Item is null
                ? diagnostic.Message
                : $"{diagnostic.Message} ({diagnostic.Item})")));
        if (result.Diagnostics.Count == 0)
            fields.Add(new ResultField("Error", "The operation did not complete successfully."));
        var failure = FirstOperationError(result.Diagnostics)
            ?? new ProductError(
                "minecraft.operation-failed",
                result.Diagnostics.Count == 0
                    ? "The operation did not complete successfully."
                    : result.Diagnostics[0].Item is null
                        ? result.Diagnostics[0].Message
                        : $"{result.Diagnostics[0].Message} ({result.Diagnostics[0].Item})");
        return new ProductCommandResult(false, fields) { Error = failure };
    }

    private static ProductCommandResult Result(
        MinecraftInstance instance,
        bool selected = false)
    {
        // The flat fields stay the machine-readable and plain truth (--json sees only them); a
        // drawing surface frames the same instance as a titled, colour-coded detail panel, so a
        // create, select, rename or configure confirmation reads as richly as instance show rather
        // than a bare key/value dump.
        var fields = new ResultField[]
        {
            new("Instance", instance.Id),
            new("Name", instance.DisplayName),
            new("Group", instance.Group ?? "ungrouped"),
            new("Minecraft", instance.GameVersion),
            new("Loader", instance.Loader is null
                ? "vanilla"
                : $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}"),
            new("Java", JavaSummary(instance.Java)),
            new("Installed", instance.Install.ActiveSeal is null
                ? instance.Install.PendingSeal is null ? "no" : "pending"
                : instance.Install.PendingSeal is null ? "yes" : "yes; update pending"),
            new("Account", instance.SelectedAccountId ?? "global default"),
            new("Pack", PackSummary(instance)),
            new("Components", ComponentsSummary(instance)),
            new("Storage", instance.StorageRoot),
            new("Memory",
                $"{instance.Launch.MinimumMemoryMiB}-{instance.Launch.MaximumMemoryMiB} MiB"),
            new("Window", WindowSummary(instance.Launch)),
            new("Server", ServerSummary(instance.Launch)),
            new("Quick Play world", QuickPlaySummary(instance.Launch)),
            new("JVM args", JvmArgsSummary(instance.Launch)),
            new("Environment", EnvironmentSummary(instance.Launch)),
            new("Pre-launch", instance.Launch.PreLaunchCommand ?? "none"),
            new("Post-exit", instance.Launch.PostExitCommand ?? "none"),
            new("Notes", instance.Notes ?? "none"),
            new("Selected", selected ? "yes" : "no"),
        };
        var view = PresentationView.Detail(
            instance.DisplayName, InstanceDetailFields(instance, selected));
        return new RichProductResult(
            true, fields, view, Instance(instance, selected));
    }

    private static bool TryLoader(
        string? loaderKind,
        string? loaderVersion,
        out MinecraftLoader? loader,
        out string? failure)
    {
        loader = null;
        failure = null;
        if (loaderKind is null)
        {
            if (loaderVersion is null)
                return true;
            failure = "--loader-version requires a --loader "
                + "(fabric, quilt, forge, neoforge or liteloader).";
            return false;
        }
        if (string.IsNullOrWhiteSpace(loaderVersion))
        {
            failure = $"{loaderKind.ToLowerInvariant()} requires --loader-version.";
            return false;
        }
        loader = loaderKind switch
        {
            nameof(LoaderKind.Quilt) => MinecraftLoader.Quilt(loaderVersion),
            nameof(LoaderKind.Forge) => MinecraftLoader.Forge(loaderVersion),
            nameof(LoaderKind.NeoForge) => MinecraftLoader.NeoForge(loaderVersion),
            nameof(LoaderKind.LiteLoader) => MinecraftLoader.LiteLoader(loaderVersion),
            _ => MinecraftLoader.Fabric(loaderVersion),
        };
        return true;
    }

}



/// <summary>The typed refusal of a Minecraft launch or guided play step.</summary>
public sealed record MinecraftLaunchRefusalView(
    string InstanceId,
    string Code,
    string Message,
    string? Next,
    IReadOnlyList<string> Warnings);

/// <summary>The typed payload of deleting one instance.</summary>
public sealed record MinecraftInstanceDeleteView(string Instance, bool Removed);

/// <summary>The typed payload of renaming one instance group.</summary>
public sealed record MinecraftInstanceGroupRenameView(string From, string To, int Instances);

/// <summary>One instance group and its member count.</summary>
internal sealed record MinecraftInstanceGroupView(string Name, int Count);

/// <summary>The groups of the local instance set, including the ungrouped count.</summary>
internal sealed record MinecraftInstanceGroupList(
    IReadOnlyList<MinecraftInstanceGroupView> Groups,
    int Ungrouped);
