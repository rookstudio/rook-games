using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Eco.Drg;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Steam;
using Re.Vocab.Core;

namespace Re.Module.Drg;

/// <summary>Registers the DRG operations and command declarations. No terminal code lives here:
/// every use case returns the shared flat fields plus a typed payload.</summary>
internal sealed class DrgProductPlugin(
    DrgGame game,
    DrgProfiles profiles,
    DrgMods mods,
    DrgIntegrator integrator,
    DrgLaunch launch,
    IExternalHandoff? handoff,
    DrgIntegrationSlot integration,
    DrgContentDeployment? deployment = null,
    IGameLaunchGate? launchGate = null,
    IExternalPlaySessions? externalPlays = null,
    DrgCodecSlot? codecSlot = null,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.drg");

    public void Configure(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var runner = new DrgTargetLaunch(game, launch, launchGate);
        builder.Contribute(VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(DrgTargetLaunch.Kind, [Aspects.Launchable], "Deep Rock Galactic via Steam"));
        builder.Export<ILaunchable>(_ => runner);
        builder.Export<IStorageBoundaryProvider>(_ => runner);
        // The owner declares both contract points; providers contribute bounded operations and
        // the runtime resolves them regardless of module registration order.
        builder.DefineExtensionPoint(
            new ExtensionPointContractDeclaration(
                DrgIntegrationPoint.Contract,
                DrgIntegrationPoint.Operations),
            DrgIntegrationPoint.Policy);
        builder.DefineExtensionPoint(
            new ExtensionPointContractDeclaration(
                DrgPakCodecContract.Contract,
                DrgPakCodecContract.Operations),
            DrgPakCodecContract.Policy);
        builder.Export<IDrgOperations>(_ => new DrgOperations(
            game, profiles, mods, integrator, launch, handoff, deployment, launchGate,
            externalPlays, selectedFiles, stagingRoot));
        builder.AddCommandsFromAssembly(
            typeof(DrgProductPlugin).Assembly, typeof(IDrgOperations));
    }

    public async Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(context);
        IExtensionContractRuntime? runtime = null;
        try
        {
            runtime = context.ExtensionContracts;
        }
        catch (NotSupportedException)
        {
            // A host without an activation-time contract runtime falls back to the service bag.
        }
        runtime ??= context.Services.GetService(typeof(IExtensionContractRuntime))
            as IExtensionContractRuntime;
        await integration.BindAsync(runtime, ct).ConfigureAwait(false);
        codecSlot?.Bind(runtime);
    }

    public Task DeactivateAsync(CancellationToken ct)
    {
        integration.Clear();
        codecSlot?.Clear();
        return Task.CompletedTask;
    }
}

/// <summary>Turns local DRG facts, Steam requests and profile changes into the shared product
/// result shape.</summary>
internal sealed class DrgOperations(
    DrgGame game,
    DrgProfiles profiles,
    DrgMods mods,
    DrgIntegrator integrator,
    DrgLaunch launch,
    IExternalHandoff? handoff,
    DrgContentDeployment? deployment = null,
    IGameLaunchGate? launchGate = null,
    IExternalPlaySessions? externalPlays = null,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null) : IDrgOperations
{
    private string StagingRoot => string.IsNullOrWhiteSpace(stagingRoot)
        ? Path.Combine(mods.Layout.CacheRoot, "staging")
        : Path.GetFullPath(stagingRoot);

    /// <inheritdoc />
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            await integrator.RefreshProviderAsync(ct).ConfigureAwait(false);
            return (operation, input) switch
            {
                ("drg.status", DrgStatusInput) => await StatusAsync(ct),
                ("drg.doctor", DrgDoctorInput) => await DoctorAsync(ct),
                ("drg.mods.lint", DrgModsLintInput value) => await LintAsync(value, ct),
                ("drg.mods.verify", DrgModsVerifyInput) => Verify(),
                ("drg.mods.gc", DrgModsGcInput value) => Gc(value),
                ("drg.mods.backups", DrgModsBackupsInput) => Backups(),
                ("drg.mods.rollback", DrgModsRollbackInput value) => await RollbackAsync(value, ct),
                ("drg.install", DrgInstallInput value) => await InstallAsync(value, ct),
                ("drg.play", DrgPlayInput value) => await PlayAsync(value, ct),
                ("drg.mods.add", DrgModsAddInput value) => await AddAsync(value, ct),
                ("drg.mods.install", DrgModsInstallInput value) => await InstallModsAsync(value, ct),
                ("drg.mods.list", DrgModsListInput) => await ListModsAsync(ct),
                ("drg.mods.enable", DrgModsEnableInput value) =>
                    await ToggleAsync(value.Mods, true, ct),
                ("drg.mods.disable", DrgModsDisableInput value) =>
                    await ToggleAsync(value.Mods, false, ct),
                ("drg.mods.remove", DrgModsRemoveInput value) => await RemoveAsync(value, ct),
                ("drg.mods.order", DrgModsOrderInput value) => await OrderAsync(value, ct),
                ("drg.mods.update", DrgModsUpdateInput value) => await UpdateAsync(value, ct),
                ("drg.mods.outdated", DrgModsOutdatedInput value) =>
                    await OutdatedAsync(value, ct),
                ("drg.mods.apply", DrgModsApplyInput value) => await ApplyAsync(value, ct),
                ("drg.mods.uninstall", DrgModsUninstallInput value) =>
                    await UninstallAsync(value, ct),
                ("drg.profiles.list", DrgProfilesListInput) => ListProfiles(),
                ("drg.profiles.create", DrgProfilesCreateInput value) => CreateProfile(value),
                ("drg.profiles.clone", DrgProfilesCloneInput value) => CloneProfile(value),
                ("drg.profiles.use", DrgProfilesUseInput value) =>
                    await UseProfileAsync(value, ct),
                ("drg.profiles.delete", DrgProfilesDeleteInput value) => DeleteProfile(value),
                _ => ProductCommandResult.Failure(
                    $"DRG operation '{operation}' is not available in this build."),
            };
        }
        catch (DrgIntegrationException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (DrgPakException exception) when (exception.Code is not null)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (DrgPakCodecException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var app = status.App;
        var integration = status.Integration;
        var fields = new List<ResultField>
        {
            new("Steam", status.SteamFound ? status.SteamRoot ?? "found" : "not found"),
            new("Steam client", status.SteamClient.Detail),
            new("Steam session", status.SteamSession.Detail),
            new("Game", app.Installed ? app.InstallDirectory ?? "installed" : "not installed"),
            new("Game state", app.InstallState),
            new("Runtime", app.Runtime),
            new("Main pak", app.MainPakPresent ? app.MainPak ?? "present" : "missing"),
            new("Build", app.BuildId ?? "—"),
            new("DLC apps", DlcText(app)),
            new("Shared depots", app.SharedDepots.Count.ToString(CultureInfo.InvariantCulture)),
            new("Profile", status.ActiveProfile is { } profile
                ? profile.Readable
                    ? $"{profile.Name} · {profile.Enabled}/{profile.Mods} enabled"
                    : $"{profile.Name} · unreadable"
                : "—"),
            new("Mods enabled", status.EnabledMods.ToString(CultureInfo.InvariantCulture)),
            new("Integration", Integration(integration)),
            new("Pak profile", integration.Profile ?? "—"),
            new("Running", status.Running ? "yes" : "no"),
            new("Runtime file", status.RuntimeFileCurrent
                ? "current"
                : status.RuntimeFilePresent ? "present" : "absent"),
            new("Audit", status.Audit is null
                ? "no profile"
                : $"{status.Audit.ErrorCount} error(s), {status.Audit.WarningCount} warning(s)"),
            new("Conflicts", status.Audit?.Conflicts.Count.ToString(CultureInfo.InvariantCulture) ?? "—"),
            new("Next", status.Next),
        };
        foreach (var warning in status.Warnings)
            fields.Add(new ResultField("Warning", warning));
        var sections = new List<FetchSection>
        {
            new(
                "Steam",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Store,
                        "Root",
                        DisplayText.Home(status.SteamRoot) ?? "not found",
                        status.SteamFound ? Emphasis.Neutral : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.State,
                        "Client",
                        status.SteamClient.Detail,
                        status.SteamClient.Running ? Emphasis.Neutral : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Key,
                        "Account",
                        status.SteamSession.Detail,
                        status.SteamSession.Known ? Emphasis.Neutral : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Play,
                        "Launch options",
                        string.IsNullOrWhiteSpace(status.Launch?.LaunchOptions)
                            ? "none"
                            : status.Launch!.LaunchOptions,
                        Emphasis.Muted),
                ]),
            new(
                "Deep Rock Galactic",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Path,
                        "Game dir",
                        DisplayText.Home(app.InstallDirectory) ?? "not installed"),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "Game",
                        app.Installed
                            ? string.IsNullOrWhiteSpace(app.BuildId)
                                ? "installed"
                                : "installed · build " + app.BuildId
                            : "not installed",
                        app.Installed ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Target,
                        "Runtime",
                        app.Runtime,
                        app.Installed ? Emphasis.Neutral : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Shield,
                        "Main pak",
                        app.MainPakPresent ? "present" : "missing",
                        app.MainPakPresent ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "DLC apps",
                        DlcText(app),
                        app.DlcAppIds.Count == 0 ? Emphasis.Muted : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Data,
                        "Shared depots",
                        app.SharedDepots.Count.ToString(CultureInfo.InvariantCulture),
                        app.SharedDepots.Count == 0 ? Emphasis.Muted : Emphasis.Neutral),
                ]),
            new(
                "Profile health",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Warning,
                        "Audit",
                        status.Audit is null
                            ? "no profile"
                            : status.Audit.ErrorCount > 0
                                ? $"{status.Audit.ErrorCount} error(s), {status.Audit.WarningCount} warning(s)"
                                : status.Audit.WarningCount > 0
                                    ? $"{status.Audit.WarningCount} warning(s)"
                                    : "clean",
                        status.Audit is null || status.Audit.Clean
                            ? Emphasis.Muted
                            : status.Audit.Healthy ? Emphasis.Warning : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Mods,
                        "Conflicts",
                        status.Audit?.Conflicts.Count.ToString(CultureInfo.InvariantCulture) ?? "—",
                        status.Audit is { Conflicts.Count: > 0 }
                            ? Emphasis.Warning
                            : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.State,
                        "Installed",
                        status.Audit is null
                            ? "—"
                            : $"{status.Audit.Mods.Count(mod => mod.Entries > 0)} readable, "
                                + $"{status.Audit.Mods.Count(mod => mod.Entries == 0)} unreadable",
                        Emphasis.Muted),
                ]),
            new(
                "External mods",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Instance,
                        "Profile",
                        status.ActiveProfile is { } activeView
                            ? activeView.Readable
                                ? $"{activeView.Name} · {activeView.Enabled}/{activeView.Mods} enabled"
                                : $"{activeView.Name} · unreadable"
                            : "—",
                        status.ActiveProfile is { Readable: true }
                            ? Emphasis.Neutral
                            : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Mods,
                        "Enabled",
                        status.EnabledMods.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Fact(
                        FetchIcon.Loader,
                        "Integration",
                        Integration(integration),
                        integration.Kind switch
                        {
                            DrgIntegrationKind.Current => Emphasis.Positive,
                            DrgIntegrationKind.None => Emphasis.Muted,
                            DrgIntegrationKind.Stale => Emphasis.Warning,
                            _ => Emphasis.Negative,
                        }),
                    ProductPresentation.Fact(
                        FetchIcon.Warning,
                        "Runtime file",
                        status.RuntimeFileCurrent
                            ? "current"
                            : status.RuntimeFilePresent ? "present" : "absent",
                        status.RuntimeFileCurrent
                            ? Emphasis.Positive
                            : status.RuntimeFilePresent ? Emphasis.Warning : Emphasis.Muted),
                ]),
        };
        var persona = status.SteamSession.PersonaName is { Length: > 0 } name
            ? name
            : status.SteamSession.AccountName;
        return new FetchProductResult(
            true,
            fields,
            ProductPresentation.Fetch(
                persona is { Length: > 0 } ? $"{persona} @ Deep Rock Galactic" : "Deep Rock Galactic",
                new FetchEmblem("Deep Rock Galactic", "drg"),
                sections,
                status.Next),
            new DrgStatusView(status, status.Warnings));
    }

    private async Task<ProductCommandResult> InstallAsync(
        DrgInstallInput input,
        CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (status.App.Installed && status.App.MainPakPresent)
        {
            return new ProductCommandResult(
                true,
                [new ResultField("Game", "already installed")],
                new DrgInstallView("already-installed", Command: null, Detail: "already installed"));
        }
        if (!status.SteamFound)
        {
            return ProductCommandResult.Refusal(
                "drg.steam-missing",
                "Steam was not found. Deep Rock Galactic is supported only through Steam.");
        }
        if (handoff is null)
        {
            return ProductCommandResult.Refusal(
                "drg.handoff-unavailable",
                "The host external handoff service is unavailable; Steam cannot be opened.");
        }
        var request = DrgSteamHandoff.Install(DrgSteam.AppId);
        var command = DrgSteamHandoff.Display(request);
        if (!input.AllowLaunch)
        {
            return new ProductCommandResult(
                true,
                [new ResultField("Action", "preview"), new ResultField("Command", command)],
                new DrgInstallView("preview", command, Detail: null));
        }
        var result = await handoff.HandoffAsync(request, ct).ConfigureAwait(false);
        var action = result.Started ? "external-handoff" : "refused";
        var detail = result.Started
            ? "Steam opened its install flow."
            : DrgSteamHandoff.ErrorText(result);
        return new ProductCommandResult(
            result.Started,
            [
                new ResultField("Action", action),
                new ResultField("Command", command),
                new ResultField("Detail", detail),
            ],
            new DrgInstallView(action, command, detail));
    }

    private async Task<ProductCommandResult> PlayAsync(DrgPlayInput input, CancellationToken ct)
    {
        var warnings = new List<string>();
        var arguments = string.IsNullOrWhiteSpace(input.Args)
            ? []
            : input.Args.Split(
                ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var profile = profiles.ActiveName ?? DrgProfiles.DefaultName;
        ProductCommandResult? applied = null;
        DrgStatus? status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (launchGate is not null && input.AllowLaunch)
        {
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(DrgGameStatus.EcosystemId, profile, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failed(new ProductError(
                    "drg.launch-gate-failed",
                    exception.Message,
                    Next: "rl content status --game eco:drg --instance " + profile));
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? "rl drg status"
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "drg.launch-blocked", reason, gateNext);
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        .. warnings.Select(warning => new ResultField("Warning", warning)),
                        new ResultField("Next", gateNext),
                    ],
                    new DrgPlayView(
                        false,
                        false,
                        "refused",
                        null,
                        failure.Message,
                        gateNext,
                        warnings.Count == 0 ? null : string.Join(' ', warnings),
                        arguments,
                        status.Integration))
                {
                    Error = failure,
                };
            }
            // The gate may have updated content or recovered a journal; read the install again.
            status = null;
        }
        else if (deployment is not null)
        {
            try
            {
                await deployment.RecoverAsync(
                    profiles.ActiveName ?? DrgProfiles.DefaultName, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failed(new ProductError(
                    "drg.deployment-recovery-failed",
                    exception.Message,
                    Next: "rl content status --game eco:drg --instance " + profile));
            }
        }
        status ??= await game.StatusAsync(ct).ConfigureAwait(false);
        if (status.Integration.Kind == DrgIntegrationKind.Stale)
        {
            if (!input.AllowWrite)
            {
                const string pakNext = "rl drg play --allow-launch --allow-write";
                var failure = new ProductError(
                    "drg.pak-stale",
                    "The active profile changed since mods_P.pak was built.",
                    pakNext);
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        new ResultField("Next", pakNext),
                    ],
                    new DrgPlayView(
                        false,
                        false,
                        "refused",
                        null,
                        failure.Message,
                        pakNext,
                        null,
                        arguments,
                        status.Integration))
                {
                    Error = failure,
                };
            }
            try
            {
                var apply = await mods.ApplyAsync(force: false, ct).ConfigureAwait(false);
                applied = new ProductCommandResult(
                    true,
                    [new ResultField("Applied", $"{apply.Mods} mod(s) · {apply.Size} bytes")]);
                status = null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                var failure = new ProductError(
                    "drg.pak-rebuild-failed",
                    exception.Message,
                    Next: "rl drg mods apply --allow-write");
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        new ResultField("Next", failure.Next!),
                    ],
                    new DrgPlayView(
                        false,
                        false,
                        "refused",
                        null,
                        failure.Message,
                        failure.Next,
                        null,
                        arguments,
                        status!.Integration))
                {
                    Error = failure,
                };
            }
        }
        var result = await launch.LaunchAsync(input.AllowLaunch, arguments, ct, status)
            .ConfigureAwait(false);
        if (await DrgExternalPlays.RecordAsync(
                externalPlays, profile, status, result, ct).ConfigureAwait(false) is { } playWarning)
        {
            warnings.Add(playWarning);
        }
        if (warnings.Count > 0)
        {
            result = result with
            {
                Warning = string.Join(' ', warnings.Append(result.Warning)
                    .Where(value => !string.IsNullOrWhiteSpace(value))),
            };
        }
        var fields = new List<ResultField>();
        if (applied is not null)
            fields.AddRange(applied.Fields);
        fields.Add(new ResultField("Action", result.Action));
        fields.AddRange(new ResultField[]
        {
            new("Command", result.Command ?? "—"),
            new("Profile", result.Integration.Profile ?? "—"),
            new("Integration", Integration(result.Integration)),
        });
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Warning is { } warning)
            fields.Add(new ResultField("Warning", warning));
        if (result.Next is { } next)
            fields.Add(new ResultField("Next", next));
        return new ProductCommandResult(
            result.Accepted || result.Preview,
            fields,
            new DrgPlayView(
                result.Accepted,
                result.Preview,
                result.Action,
                result.Command,
                result.Error,
                result.Next,
                result.Warning,
                result.Arguments,
                result.Integration));
    }

    private async Task<ProductCommandResult> AddAsync(DrgModsAddInput input, CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "drg.write-not-allowed",
                "Adding a mod writes the launcher library; pass --allow-write.");
        }
        var staged = new List<DrgStagedInput>();
        DrgModAddResult result;
        try
        {
            var sources = await SourcesAsync(
                input.Sources, input.File, input.Name, staged, ct).ConfigureAwait(false);
            result = await mods.AddAsync(sources, input.AllowNetwork, ct).ConfigureAwait(false);
        }
        finally
        {
            foreach (var item in staged)
                item.Dispose();
        }
        var listing = await mods.ListAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", listing.Profile),
            new("Added", string.Join(", ", result.Added.Select(mod => mod.Name))),
            new("Integration", Integration(listing.Integration)),
            new("Next", "rl drg mods apply --allow-write"),
        };
        foreach (var warning in result.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(
            true,
            fields,
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration) { Add = result });
    }

    private async Task<ProductCommandResult> InstallModsAsync(
        DrgModsInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "drg.write-not-allowed",
                "Installing writes the library and mods_P.pak; pass --allow-write.");
        }
        var staged = new List<DrgStagedInput>();
        DrgModAddResult added;
        try
        {
            var sources = await SourcesAsync(
                input.Sources, input.File, input.Name, staged, ct).ConfigureAwait(false);
            added = await mods.AddAsync(sources, input.AllowNetwork, ct).ConfigureAwait(false);
        }
        finally
        {
            foreach (var item in staged)
                item.Dispose();
        }
        DrgApplyResult? apply = null;
        if (!mods.IsGameRunning)
        {
            try
            {
                apply = await mods.ApplyAsync(force: false, ct).ConfigureAwait(false);
            }
            catch (DrgGameRunningException)
            {
                // The game started between the check and the rebuild. The sources are already in
                // the profile and library; report the pak as pending instead of a failed install.
            }
        }
        if (apply is null)
        {
            var pendingListing = await mods.ListAsync(ct).ConfigureAwait(false);
            var pendingFields = new List<ResultField>
            {
                new("Profile", pendingListing.Profile),
                new("Added", string.Join(", ", added.Added.Select(mod => mod.Name))),
                new("Mods", pendingListing.Mods.Count.ToString(CultureInfo.InvariantCulture)),
                new("Integration", Integration(pendingListing.Integration)),
                new("Pending",
                    "The game is running, so mods_P.pak was not rebuilt. Close the game, then "
                    + "launch through Rook to rebuild it before the game starts."),
                new("Next", "rl drg play --allow-launch --allow-write"),
            };
            foreach (var warning in added.Warnings)
                pendingFields.Add(new ResultField("Warning", warning));
            if (pendingListing.Audit is { ErrorCount: > 0 } audit)
            {
                pendingFields.Add(new ResultField(
                    "Warning",
                    $"{audit.ErrorCount} audit error(s) will block the rebuild; fix the audit "
                    + "findings before rebuilding."));
            }
            return new ProductCommandResult(
                true,
                pendingFields,
                new DrgIntegrationView(null, null, pendingListing.Integration));
        }
        var fields = new List<ResultField>
        {
            new("Profile", apply.Profile),
            new("Added", string.Join(", ", added.Added.Select(mod => mod.Name))),
        };
        var state = await integrator.InspectAsync(apply.Profile, ct).ConfigureAwait(false);
        fields.Add(new ResultField(
            "Mods", apply.Mods.ToString(CultureInfo.InvariantCulture)));
        fields.Add(new ResultField("Pak", apply.PakPath));
        fields.Add(new ResultField("Size", apply.Size.ToString(CultureInfo.InvariantCulture)));
        fields.Add(new ResultField("Sha256", apply.Sha256));
        fields.Add(new ResultField("Integration", Integration(state)));
        foreach (var warning in added.Warnings.Concat(apply.Warnings).Distinct(StringComparer.Ordinal))
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(true, fields, new DrgIntegrationView(apply, null, state));
    }

    private async Task<ProductCommandResult> ListModsAsync(CancellationToken ct)
    {
        var listing = await mods.ListAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", listing.Profile),
            new("Integration", Integration(listing.Integration)),
            new("Mods", listing.Mods.Count.ToString(CultureInfo.InvariantCulture)),
        };
        if (listing.Audit is { } audit)
        {
            fields.Add(new ResultField(
                "Audit",
                $"{audit.ErrorCount} error(s), {audit.WarningCount} warning(s), "
                + $"{audit.Conflicts.Count} conflict(s)"));
        }
        foreach (var mod in listing.Mods)
        {
            fields.Add(new ResultField(
                mod.Name,
                $"{(mod.Enabled ? "enabled" : "disabled")} · {mod.PakVersion} · "
                + $"{mod.Entries} entries · order {mod.Order}"));
        }
        var table = listing.Mods.Count == 0
            ? ProductPresentation.Panel("DRG mods", fields)
            : ProductPresentation.Table(
                "DRG mods · " + listing.Profile,
                [" ", "Mod", "Version", "Entries", "Issues", "Source"],
                listing.Mods.Select(mod => new[]
                {
                    ProductPresentation.Cell(
                        mod.Enabled ? "●" : "○",
                        mod.Enabled ? Emphasis.Accent : Emphasis.Muted),
                    ProductPresentation.Cell(
                        mod.Name,
                        mod.Issues > 0 ? Emphasis.Warning : Emphasis.Neutral),
                    ProductPresentation.Cell(mod.PakVersion, Emphasis.Muted),
                    ProductPresentation.Cell(
                        mod.Entries.ToString(CultureInfo.InvariantCulture),
                        mod.Entries == 0 ? Emphasis.Negative : Emphasis.Muted),
                    ProductPresentation.Cell(
                        mod.Issues == 0 && mod.Conflicts == 0
                            ? "ok"
                            : $"{mod.Issues} issue(s) · {mod.Conflicts} conflict(s)",
                        mod.Issues > 0 ? Emphasis.Warning : Emphasis.Muted),
                    ProductPresentation.Cell(SourceLabel(mod), Emphasis.Muted),
                }));
        return new RichProductResult(
            true,
            fields,
            table,
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration)
            {
                Audit = listing.Audit,
            });
    }

    private async Task<ProductCommandResult> DoctorAsync(CancellationToken ct)
    {
        var report = await DrgDoctor.InspectAsync(game, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Health", report.Healthy ? "healthy" : "unhealthy"),
            new("Checks", report.Checks.Count.ToString(CultureInfo.InvariantCulture)),
            new("Warnings", report.Warnings.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var check in report.Checks)
            fields.Add(new ResultField(check.Label, $"{Token(check.Status)}: {check.Detail}"));
        var rows = report.Checks.Select(check => new[]
        {
            ProductPresentation.Cell(
                check.Status == DrgCheckStatus.Pass
                    ? "✓"
                    : check.Status == DrgCheckStatus.Warning ? "!" : "✖",
                check.Status == DrgCheckStatus.Pass
                    ? Emphasis.Positive
                    : check.Status == DrgCheckStatus.Warning ? Emphasis.Warning : Emphasis.Negative),
            ProductPresentation.Cell(check.Label, Emphasis.Neutral),
            ProductPresentation.Cell(Token(check.Status), check.Status == DrgCheckStatus.Pass
                ? Emphasis.Positive
                : check.Status == DrgCheckStatus.Warning ? Emphasis.Warning : Emphasis.Negative),
            ProductPresentation.Cell(
                check.Detail + (check.Fix is null ? string.Empty : " · " + check.Fix),
                check.Status == DrgCheckStatus.Pass ? Emphasis.Muted : Emphasis.Neutral),
        }).ToArray();
        var view = new PresentationView(
        [
            new FieldsSection([
                new PresentedField("Health", new PresentedValue(
                    report.Healthy ? "healthy" : "unhealthy",
                    report.Healthy ? Emphasis.Positive : Emphasis.Negative)),
                new PresentedField("Warnings", new PresentedValue(
                    report.Warnings.ToString(CultureInfo.InvariantCulture), Emphasis.Muted)),
            ]) { Title = "Health check" },
            new TableSection([" ", "Check", "Status", "Detail"], rows) { Title = "Checks" },
        ]);
        return new RichProductResult(true, fields, view, new DrgDoctorView(report));
    }

    private async Task<ProductCommandResult> LintAsync(DrgModsLintInput input, CancellationToken ct)
    {
        var report = await mods.AuditAsync(input.Base, input.Deep, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", report.Profile),
            new("Errors", report.ErrorCount.ToString(CultureInfo.InvariantCulture)),
            new("Warnings", report.WarningCount.ToString(CultureInfo.InvariantCulture)),
            new("Notes", report.InfoCount.ToString(CultureInfo.InvariantCulture)),
            new("Conflicts", report.Conflicts.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var issue in report.Issues)
            fields.Add(new ResultField(issue.Code, issue.Message));
        var rows = report.Issues
            .OrderByDescending(issue => issue.Severity)
            .Select(issue => new[]
            {
                ProductPresentation.Cell(
                    issue.Severity == DrgIssueSeverity.Error
                        ? "✖"
                        : issue.Severity == DrgIssueSeverity.Warning ? "!" : "i",
                    issue.Severity == DrgIssueSeverity.Error
                        ? Emphasis.Negative
                        : issue.Severity == DrgIssueSeverity.Warning
                            ? Emphasis.Warning
                            : Emphasis.Muted),
                ProductPresentation.Cell(issue.Code, Emphasis.Muted),
                ProductPresentation.Cell(issue.Message, Emphasis.Neutral),
                ProductPresentation.Cell(string.Join(", ", issue.Mods), Emphasis.Muted),
                ProductPresentation.Cell(issue.Path ?? "—", Emphasis.Muted),
            }).ToArray();
        var view = report.Issues.Count == 0
            ? ProductPresentation.Panel("Profile audit", fields)
            : new PresentationView(
            [
                new FieldsSection(fields
                    .Where(field => field.Label is "Errors" or "Warnings" or "Notes" or "Conflicts")
                    .Select(field => new PresentedField(
                        field.Label, new PresentedValue(
                            field.Value,
                            field.Label == "Errors" && field.Value != "0"
                                ? Emphasis.Negative
                                : Emphasis.Muted)))
                    .ToArray()) { Title = "Profile audit" },
                new TableSection(
                    [" ", "Finding", "Detail", "Mods", "Path"], rows) { Title = "Findings" },
            ]);
        return new RichProductResult(true, fields, view, new DrgAuditView(report));
    }



    private ProductCommandResult Backups()
    {
        var backups = mods.Backups();
        var fields = new List<ResultField>
        {
            new("Backups", backups.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var backup in backups)
            fields.Add(new ResultField(
                backup.Id,
                $"{backup.Profile} · {backup.Size} bytes · {backup.CreatedAt:u}"));
        var rows = backups.Select(backup => new[]
        {
            ProductPresentation.Cell(backup.Id, Emphasis.Accent),
            ProductPresentation.Cell(backup.Profile, Emphasis.Neutral),
            ProductPresentation.Cell(backup.Size.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
            ProductPresentation.Cell(backup.CreatedAt.ToString("u"), Emphasis.Muted),
        }).ToArray();
        var view = backups.Count == 0
            ? ProductPresentation.Panel("Integration backups", fields)
            : new PresentationView(
            [
                new TableSection(["Backup", "Profile", "Size", "Created"], rows)
                {
                    Title = "Integration backups",
                },
            ]);
        return new RichProductResult(true, fields, view, new DrgBackupsView(backups));
    }

    private async Task<ProductCommandResult> RollbackAsync(
        DrgModsRollbackInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "drg.write-not-allowed",
                "Restoring a backup writes mods_P.pak; pass --allow-write.");
        }
        var result = await mods.RollbackAsync(input.To, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Backup", result.Id),
            new("Profile", result.Profile),
            new("Integration", Integration(result.State)),
            new("Detail", result.Detail),
        };
        return new ProductCommandResult(true, fields, new DrgRollbackView(result));
    }

    private ProductCommandResult Verify()
    {
        var report = mods.Verify();
        var fields = new List<ResultField>
        {
            new("Checked", report.Checked.ToString(CultureInfo.InvariantCulture)),
            new("Failed", report.Failed.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var entry in report.Entries)
            fields.Add(new ResultField(entry.Name, entry.Ok ? "ok" : entry.Detail));
        var rows = report.Entries.Select(entry => new[]
        {
            ProductPresentation.Cell(
                entry.Ok ? "✓" : "✖", entry.Ok ? Emphasis.Positive : Emphasis.Negative),
            ProductPresentation.Cell(entry.Name, Emphasis.Neutral),
            ProductPresentation.Cell(entry.Detail, entry.Ok ? Emphasis.Muted : Emphasis.Negative),
        }).ToArray();
        var view = report.Entries.Count == 0
            ? ProductPresentation.Panel("Library verification", fields)
            : new PresentationView(
            [
                new TableSection([" ", "Mod", "Detail"], rows) { Title = "Library verification" },
            ]);
        return new RichProductResult(true, fields, view, new DrgVerifyView(report));
    }

    private static string SourceLabel(DrgInstalledMod mod)
    {
        if (mod.Url is { Length: > 0 } url
            && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return uri.Host;
        var name = Path.GetFileName(mod.Source);
        return name.Length == 0 ? "local" : name;
    }

    private static string Token(DrgCheckStatus status) => status switch
    {
        DrgCheckStatus.Pass => "pass",
        DrgCheckStatus.Warning => "warning",
        _ => "fail",
    };

    private async Task<ProductCommandResult> ToggleAsync(
        string names,
        bool enabled,
        CancellationToken ct)
    {
        var listing = await mods.SetEnabledAsync(Names(names), enabled, ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", listing.Profile),
                new ResultField("Integration", Integration(listing.Integration)),
                new ResultField(
                    enabled ? "Enabled" : "Disabled",
                    string.Join(", ", listing.Mods.Where(mod => mod.Enabled == enabled)
                        .Select(mod => mod.Name))),
                new ResultField("Next", "rl drg mods apply --allow-write"),
            ],
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration));
    }

    private async Task<ProductCommandResult> RemoveAsync(
        DrgModsRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                "drg.confirmation-required",
                "Removing profile entries needs --yes.");
        }
        var listing = await mods.RemoveAsync(Names(input.Mods), ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", listing.Profile),
                new ResultField("Integration", Integration(listing.Integration)),
                new ResultField("Next", "rl drg mods apply --allow-write"),
            ],
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration));
    }

    private async Task<ProductCommandResult> OrderAsync(
        DrgModsOrderInput input,
        CancellationToken ct)
    {
        var listing = await mods.MoveToFrontAsync(Names(input.Mods), ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", listing.Profile),
                new ResultField(
                    "Order",
                    string.Join(" > ", listing.Mods.Where(mod => mod.Enabled)
                        .Select(mod => mod.Name))),
                new ResultField("Next", "rl drg mods apply --allow-write"),
            ],
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration));
    }

    private async Task<ProductCommandResult> UpdateAsync(
        DrgModsUpdateInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "drg.update-not-allowed",
                "Updating URL-backed mods needs --allow-network and --allow-write.");
        }
        var result = await mods.RefreshAsync(Names(input.Mods), input.AllowNetwork, ct)
            .ConfigureAwait(false);
        var listing = await mods.ListAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", listing.Profile),
            new("Updated", string.Join(", ", result.Added.Select(mod => mod.Name))),
            new("Unchanged", string.Join(", ", result.Unchanged)),
            new("Integration", Integration(listing.Integration)),
            new("Next", "rl drg mods apply --allow-write"),
        };
        foreach (var warning in result.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(
            true,
            fields,
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration) { Add = result });
    }

    private async Task<ProductCommandResult> OutdatedAsync(
        DrgModsOutdatedInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork)
        {
            return ProductCommandResult.Refusal(
                "drg.network-not-allowed",
                "Checking mod.io updates needs --allow-network.");
        }
        var listing = await mods.CheckUpdatesAsync(true, ct).ConfigureAwait(false);
        var report = listing.Updates ?? new DrgModIoUpdateReport(0, 0, [], []);
        var fields = new List<ResultField>
        {
            new("Profile", listing.Profile),
            new("Checked", report.Checked.ToString(CultureInfo.InvariantCulture)),
            new("Updates", report.Updates.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var entry in report.Entries)
        {
            fields.Add(new ResultField(
                entry.UpdateAvailable ? "Update" : "Current",
                $"{entry.Name}: installed {Describe(entry.InstalledVersion, entry.InstalledFileId)}"
                + $", latest {Describe(entry.LatestVersion, entry.LatestFileId)}"));
        }
        if (report.Updates > 0)
            fields.Add(new ResultField("Next", "rl drg mods update all --allow-network --allow-write"));
        foreach (var warning in report.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(
            true,
            fields,
            new DrgModsView(listing.Mods, listing.Profile, listing.Integration)
            {
                Updates = report,
            });
    }

    private static string Describe(string? version, long? fileId) =>
        version ?? (fileId is { } id ? $"file {id}" : "unknown");

    private ProductCommandResult Gc(DrgModsGcInput input)
    {
        if (!input.DryRun && (!input.AllowWrite || !input.Yes))
        {
            return ProductCommandResult.Refusal(
                "drg.gc-not-allowed",
                "Deleting unreferenced library files needs --allow-write and --yes; use --dry-run "
                + "to list them.");
        }
        var report = mods.Gc(input.DryRun);
        var reclaimed = report.Removed.Sum(file => file.Size);
        var fields = new List<ResultField>
        {
            new("Library files", report.Files.ToString(CultureInfo.InvariantCulture)),
            new("Referenced", report.Referenced.ToString(CultureInfo.InvariantCulture)),
            new("Orphaned", report.Orphaned.ToString(CultureInfo.InvariantCulture)),
            new("Orphaned bytes", report.OrphanedBytes.ToString(CultureInfo.InvariantCulture)),
            new(input.DryRun ? "Would delete" : "Deleted",
                report.Removed.Count.ToString(CultureInfo.InvariantCulture)),
            new("Reclaimed", reclaimed.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var file in report.Removed)
            fields.Add(new ResultField("File", $"{file.Sha256[..12]}… · {file.Size} B"));
        foreach (var warning in report.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(true, fields, new DrgGcView(report));
    }

    private async Task<ProductCommandResult> ApplyAsync(
        DrgModsApplyInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "drg.write-not-allowed",
                "Applying a profile writes mods_P.pak; pass --allow-write.");
        }
        var apply = await mods.ApplyAsync(input.Force, ct).ConfigureAwait(false);
        var state = await integrator.InspectAsync(apply.Profile, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Profile", apply.Profile),
            new("Mods", apply.Mods.ToString(CultureInfo.InvariantCulture)),
            new("Pak", apply.PakPath),
            new("Size", apply.Size.ToString(CultureInfo.InvariantCulture)),
            new("Sha256", apply.Sha256),
            new("Duration", apply.Duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)
                + " s"),
            new("Integration", Integration(state)),
        };
        foreach (var warning in apply.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(true, fields, new DrgIntegrationView(apply, null, state));
    }

    private async Task<ProductCommandResult> UninstallAsync(
        DrgModsUninstallInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                "drg.confirmation-required",
                "Removing mods_P.pak needs --yes.");
        }
        var result = await mods.UninstallAsync(input.Force, ct).ConfigureAwait(false);
        var state = await integrator.InspectAsync(profiles.EnsureDefaultActive(), ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Removed", result.Removed ? "yes" : "no"),
            new("Pak", result.PakPath ?? "—"),
            new("Detail", result.Detail),
            new("Integration", Integration(state)),
        };
        foreach (var warning in result.Warnings)
            fields.Add(new ResultField("Warning", warning));
        return new ProductCommandResult(true, fields, new DrgIntegrationView(null, result, state));
    }

    private ProductCommandResult ListProfiles()
    {
        var list = profiles.List();
        var active = profiles.ActiveName;
        var fields = new List<ResultField>
        {
            new("Active", active ?? "—"),
            new("Profiles", list.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var profile in list)
        {
            fields.Add(new ResultField(
                profile.Name,
                $"{profile.Enabled}/{profile.Mods} enabled"
                + (profile.Active ? " · active" : string.Empty)));
        }
        var rows = list.Select(profile => new[]
        {
            ProductPresentation.Cell(
                profile.Active ? "●" : "○",
                profile.Active ? Emphasis.Accent : Emphasis.Muted),
            ProductPresentation.Cell(profile.Name, Emphasis.Neutral),
            ProductPresentation.Cell(
                $"{profile.Enabled}/{profile.Mods}", Emphasis.Muted),
            ProductPresentation.Cell(profile.Root, Emphasis.Muted),
        }).ToArray();
        var view = list.Count == 0
            ? ProductPresentation.Panel("DRG profiles", fields)
            : new PresentationView(
            [
                new TableSection([" ", "Profile", "Enabled", "Root"], rows)
                {
                    Title = "DRG profiles",
                },
            ]);
        return new RichProductResult(true, fields, view, new DrgProfilesView(list, active));
    }

    private ProductCommandResult CreateProfile(DrgProfilesCreateInput input)
    {
        var profile = profiles.Create(input.Name);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", profile.Name),
                new ResultField("Next", "rl drg profiles use " + profile.Name + " --yes"),
            ],
            new DrgProfileView(profile, profiles.ActiveName, []));
    }

    private ProductCommandResult CloneProfile(DrgProfilesCloneInput input)
    {
        var profile = profiles.Clone(input.Source, input.Target);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", profile.Name),
                new ResultField("Source", input.Source),
                new ResultField("Mods", profile.Mods.ToString(CultureInfo.InvariantCulture)),
            ],
            new DrgProfileView(profile, profiles.ActiveName, []));
    }

    private async Task<ProductCommandResult> UseProfileAsync(
        DrgProfilesUseInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                "drg.confirmation-required",
                "Switching the active profile needs --yes.");
        }
        var result = profiles.Use(input.Name);
        var integration = await integrator.InspectAsync(input.Name, ct).ConfigureAwait(false);
        var warnings = new List<string>();
        if (integration.Installed && !integration.IsCurrent)
        {
            warnings.Add(
                "The installed mods_P.pak does not match this profile; run: "
                + "rl drg mods apply --allow-write");
        }
        return new ProductCommandResult(
            true,
            [
                new ResultField("Profile", result.Profile.Name),
                new ResultField("Previous", result.Previous ?? "—"),
                new ResultField("Integration", Integration(integration)),
                new ResultField("Next", "rl drg mods apply --allow-write"),
            ],
            new DrgProfileView(result.Profile, result.Previous, warnings));
    }

    private ProductCommandResult DeleteProfile(DrgProfilesDeleteInput input)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Refusal(
                "drg.confirmation-required",
                "Deleting a profile needs --yes.");
        }
        var active = profiles.ActiveName;
        profiles.Delete(input.Name);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Deleted", input.Name),
                new ResultField("Active", active ?? "—"),
            ],
            new DrgProfileView(
                new DrgProfileSummary(input.Name, false, 0, 0, profiles.Layout.ProfileRoot(input.Name)),
                active,
                []));
    }

    private async Task<IReadOnlyList<DrgModSource>> SourcesAsync(
        string? sources,
        string? file,
        string? name,
        List<DrgStagedInput> staged,
        CancellationToken ct)
    {
        var values = string.IsNullOrWhiteSpace(sources)
            ? []
            : sources.Split(
                [',', '\n', '\r'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(file))
            files.Add(file.Trim());
        if (values.Length == 0 && files.Count == 0)
        {
            throw new ArgumentException(
                "At least one mod source or --file is required.", nameof(sources));
        }
        if (values.Length + files.Count > 1 && !string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException(
                "--name can only be used when adding one source at a time.", nameof(name));
        }
        var result = new List<DrgModSource>(values.Length + files.Count);
        foreach (var value in values)
        {
            if (selectedFiles is not null && IsLocalSource(value))
            {
                throw new InvalidOperationException(
                    $"Local mod file '{value}' must be passed with --file so the host can stage "
                    + "it.");
            }
            result.Add(new DrgModSource(value, name));
        }
        foreach (var path in files)
        {
            var stagedFile = await DrgSelectedFiles.StageAsync(
                selectedFiles, path, StagingRoot, ct).ConfigureAwait(false);
            staged.Add(stagedFile);
            result.Add(new DrgModSource(
                stagedFile.OriginalPath,
                name,
                stagedFile.Staged ? stagedFile.Path : null));
        }
        return result;
    }

    private static bool IsLocalSource(string value) =>
        !DrgModIoLink.TryParse(value, out _)
        && !(Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https");

    private static IReadOnlyList<string> Names(string values) =>
        values.Split(
            [',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string DlcText(DrgAppState app) =>
        app.DlcAppIds.Count == 0
            ? "none recorded"
            : string.Join(
                ", ",
                app.DlcAppIds.Select(id => id.ToString(CultureInfo.InvariantCulture)));

    private static string Integration(DrgIntegrationState state) => state.Kind switch
    {
        DrgIntegrationKind.None => "not installed",
        DrgIntegrationKind.Current => "installed · current",
        DrgIntegrationKind.Stale => "installed · stale",
        DrgIntegrationKind.Foreign => "foreign (another integrator)",
        DrgIntegrationKind.Invalid => "invalid",
        _ => state.Kind.ToString(),
    };

    private static string Display(string program, IReadOnlyList<string> arguments) =>
        string.Join(' ', new[] { Quote(program) }.Concat(arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;
}


/// <summary>Starts the external play watch after Steam accepts a DRG launch handoff. Steam owns
/// the process, so the watcher only observes the known DRG process names and never claims
/// supervision.</summary>
internal static class DrgExternalPlays
{
    public static async Task<string?> RecordAsync(
        IExternalPlaySessions? sessions,
        string profile,
        DrgStatus? status,
        DrgLaunchResult result,
        CancellationToken ct)
    {
        if (sessions is null
            || !result.Accepted
            || !string.Equals(result.Action, "external-handoff", StringComparison.Ordinal))
        {
            return null;
        }

        var start = new PlaySessionStart(
            GameId: DrgGameStatus.EcosystemId,
            GameName: DrgSteam.DisplayName,
            InstanceId: profile,
            InstanceName: profile,
            Version: string.IsNullOrWhiteSpace(status?.App.BuildId) ? null : status.App.BuildId,
            Source: PlaySessionSources.External,
            Tracking: PlayTrackingModes.External);
        var watch = new ExternalPlayWatch(
            start,
            new ProcessQuerySpec(DrgSteam.ProcessNames));
        try
        {
            await sessions.BeginAsync(watch, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return "The hand-off started, but the external play session was not recorded: "
                + exception.Message;
        }
    }
}
