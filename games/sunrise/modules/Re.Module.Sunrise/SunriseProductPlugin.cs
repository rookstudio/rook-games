using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Application.Product;
using Re.Module.Sdk;
using Re.Module.Sunrise;
using Re.Contracts.Commands;
using Re.Eco.Sunrise;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Sunrise;

/// <summary>The separate Sunrise product surface. It owns local installation, preparation,
/// instances and the selected session, and routes Play through the same consented launch workflow
/// as any other ecosystem.</summary>
internal sealed class SunriseProductPlugin(
    ISunriseLauncher launcher,
    ILaunchWorkflow launch,
    ISunriseSessionSource? sessions = null,
    SunriseInstaller? installer = null,
    SunrisePreparation? preparation = null,
    SunriseState? state = null,
    IProgress<OperationProgress>? operationProgress = null,
    Action<IStore>? activateStore = null,
    IPlayStats? stats = null,
    IGameLaunchGate? launchGate = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.sunrise");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ISunriseOperations>(_ =>
            new SunriseOperationsAdapter(
                launcher, launch, sessions, installer, preparation, state, operationProgress,
                stats, launchGate));
        builder.Export<ISunriseInstanceListing>(_ => new SunriseInstanceListing(launcher));
        builder.AddCommandsFromAssembly(
            typeof(SunriseProductPlugin).Assembly, typeof(ISunriseOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        // The host wraps its store in the migration-aware ComponentStore; a registration-time
        // raw store would bypass component migrations. Bind the activated view instead.
        activateStore?.Invoke(context.Store);
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns local Sunrise facts into the same product result shape every other command uses,
/// so JSON scripts and the terminal see one contract.</summary>
internal sealed class SunriseOperationsAdapter(
    ISunriseLauncher launcher,
    ILaunchWorkflow launch,
    ISunriseSessionSource? sessions = null,
    SunriseInstaller? installer = null,
    SunrisePreparation? preparation = null,
    SunriseState? state = null,
    IProgress<OperationProgress>? operationProgress = null,
    IPlayStats? stats = null,
    IGameLaunchGate? launchGate = null) : ISunriseOperations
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
                ("sunrise.status", SunriseStatusInput) => await StatusAsync(ct),
                ("sunrise.instances", SunriseInstancesInput) => await InstancesAsync(ct),
                ("sunrise.show", SunriseShowInput value) => await ShowAsync(value, ct),
                ("sunrise.play", SunrisePlayInput value) => await PlayAsync(value, ct),
                ("sunrise.install", SunriseInstallInput value) => await InstallAsync(value, ct),
                ("sunrise.prepare", SunrisePrepareInput value) => await PrepareAsync(value, ct),
                ("sunrise.setup", SunriseSetupInput value) => await SetupAsync(value, ct),
                ("sunrise.create", SunriseCreateInput value) => await CreateAsync(value, ct),
                ("sunrise.import", SunriseImportInput value) => await ImportAsync(value, ct),
                ("sunrise.server.command", SunriseServerCommandInput) => await ServerCommandAsync(ct),
                ("sunrise.select", SunriseSelectInput value) => await SelectAsync(value, ct),
                ("sunrise.remove", SunriseRemoveInput value) => await RemoveAsync(value, ct),
                ("sunrise.versions", SunriseVersionsInput value) => await VersionsAsync(value, ct),
                ("sunrise.accounts", SunriseAccountsInput) => await AccountsAsync(ct),
                ("sunrise.mods", SunriseModsInput value) => await ModsAsync(value, ct),
                ("sunrise.packs", SunrisePacksInput value) => await PacksAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Sunrise operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await launcher.StatusAsync(ct);
        var play = await GameStatusPlayProjection.ReadGameAsync(stats, SunriseIds.Ecosystem, ct);
        var platformSession = sessions is not null && await sessions.CanProvideAsync(ct);
        var selected = status.SelectedInstance;
        var tag = status.Versions.Selected;
        var playSession = platformSession
            ? "online account with an official Java session selected"
            : "no account that proves Minecraft: Java Edition ownership; sign in to prepare and play";
        var next = SunriseGameStatus.ProseNextCommand(status, platformSession);
        var notice = SunriseNotices.Unofficial;
        var fields = new List<ResultField>
        {
            new("Installation", status.LauncherPath),
            new("Build", tag ?? "none"),
            new("Prepared", tag is null ? "no build" : status.Prepared ? "yes" : "no"),
            new("Instances", status.Instances.Count.ToString()),
            new("Selected instance", selected is null
                ? "none"
                : $"{selected.Name} ({selected.Id})"),
            new("Play session", playSession),
            new("Notice", notice),
        };
        fields.Add(new ResultField("Next", next));
        var sections = new List<FetchSection>
        {
            new(
                "Sunrise",
                [
                    ProductPresentation.Fact(FetchIcon.Launcher, "Launcher", status.LauncherVersion),
                    ProductPresentation.Fact(
                        FetchIcon.Build,
                        "Build",
                        tag ?? "none",
                        tag is null ? Emphasis.Muted : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Installed,
                        "Prepared",
                        tag is null ? "no build" : status.Prepared ? "yes" : "no",
                        tag is null
                            ? Emphasis.Muted
                            : status.Prepared ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(
                        FetchIcon.Instances, "Instances", status.Instances.Count.ToString()),
                    ProductPresentation.Fact(
                        FetchIcon.Instance,
                        "Selected instance",
                        selected is null ? "none" : $"{selected.Name} ({selected.Id})",
                        selected is null ? Emphasis.Muted : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Session,
                        "Play session",
                        playSession,
                        platformSession ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(FetchIcon.Data, "Installation", status.LauncherPath),
                    ProductPresentation.Fact(
                        FetchIcon.Warning, "Notice", notice, Emphasis.Warning),
                ]),
        };
        return new FetchProductResult(
            true,
            fields,
            ProductPresentation.Fetch(
                selected?.Name ?? "Sunrise (unofficial)",
                new FetchEmblem("Sunrise", "sunrise"),
                sections,
                next),
            new SunriseStatusView(
                status.LauncherPath,
                status.LauncherVersion,
                tag,
                status.Prepared,
                selected?.Id,
                playSession,
                next,
                status.Instances
                    .Select(instance => View(instance, Activity(play, instance.Id)))
                    .ToArray()));
    }

    private async Task<ProductCommandResult> InstancesAsync(CancellationToken ct)
    {
        var instances = await launcher.InstancesAsync(ct);
        if (instances.Count == 0)
            return ProductCommandResult.Success("Instances", "none")
                with { Payload = new SunriseInstanceList([]) };

        var play = await GameStatusPlayProjection.ReadGameAsync(stats, SunriseIds.Ecosystem, ct);
        var rows = instances
            .Select(instance => (Instance: instance, Activity: Activity(play, instance.Id)))
            .ToArray();
        var fields = rows
            .Select(row => new ResultField(
                $"{row.Instance.Name} ({row.Instance.Id})",
                $"{row.Instance.Kind}; {row.Instance.SunriseVersion}; {Played(row.Activity)}"))
            .ToArray();
        var view = ProductPresentation.Table(
            "Sunrise instances",
            [" ", "Name", "Id", "Kind", "Version", "Played"],
            rows.Select(row => new[]
            {
                ProductPresentation.Cell(
                    row.Instance.Selected ? "\u25cf" : " ",
                    row.Instance.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(
                    row.Instance.Name,
                    row.Instance.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(row.Instance.Id, Emphasis.Muted),
                ProductPresentation.Cell(row.Instance.Kind),
                ProductPresentation.Cell(row.Instance.SunriseVersion),
                ProductPresentation.Cell(Played(row.Activity), Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view,
            new SunriseInstanceList(rows
                .Select(row => View(row.Instance, row.Activity))
                .ToArray()));
    }

    private async Task<ProductCommandResult> ShowAsync(
        SunriseShowInput input,
        CancellationToken ct)
    {
        var instance = await SunriseResolver.ResolveAsync(launcher, input.Instance, ct);
        var play = await GameStatusPlayProjection.ReadGameAsync(stats, SunriseIds.Ecosystem, ct);
        var activity = Activity(play, instance.Id);
        var fields = Fields(instance, activity);
        return new RichProductResult(
            true, fields, ProductPresentation.Panel(instance.Name, fields),
            View(instance, activity));
    }

    private async Task<ProductCommandResult> PlayAsync(
        SunrisePlayInput input,
        CancellationToken ct)
    {
        if (!await LicensedAsync(ct).ConfigureAwait(false))
        {
            return Unlicensed(error => new SunrisePlayView(
                input.Instance ?? "selected",
                "refused",
                Preview: false,
                Started: false,
                ExitCode: null,
                Consent: null,
                RefusalCode: error.Code,
                Refusal: error.Message,
                RefusalDetail: null,
                Error: error.Message,
                Diagnostics: null,
                Caveat: null,
                Next: error.Next,
                Warnings: []));
        }
        if (!input.Offline && !string.IsNullOrWhiteSpace(input.Username))
        {
            return ProductCommandResult.Failure(
                "--username only applies to --offline Play; online Play uses the selected "
                + "online account. Offline form: " + SunriseGameStatus.OfflinePlayCommand);
        }
        var instance = await SunriseResolver.ResolveAsync(launcher, input.Instance, ct);
        var warnings = new List<string>();
        if (launchGate is not null && input.AllowLaunch)
        {
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(SunriseIds.Ecosystem, instance.Id, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failed(new ProductError(
                    "sunrise.launch-gate-failed",
                    exception.Message,
                    await NextAfterPlayAsync(ct).ConfigureAwait(false)));
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? await NextAfterPlayAsync(ct).ConfigureAwait(false)
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "sunrise.launch-blocked", reason, gateNext);
                var blocked = new SunrisePlayView(
                    $"{instance.Name} ({instance.Id})",
                    "refused",
                    Preview: false,
                    Started: false,
                    ExitCode: null,
                    Consent: null,
                    RefusalCode: failure.Code,
                    Refusal: reason,
                    RefusalDetail: null,
                    Error: reason,
                    Diagnostics: null,
                    Caveat: null,
                    Next: gateNext,
                    Warnings: warnings.ToArray());
                return new ProductCommandResult(
                    false,
                    [
                        new ResultField("Instance", $"{instance.Name} ({instance.Id})"),
                        new ResultField("Error code", failure.Code),
                        new ResultField("Error", failure.Message),
                        .. warnings.Select(warning => new ResultField("Warning", warning)),
                        new ResultField("Next", gateNext),
                    ],
                    blocked)
                {
                    Error = failure,
                };
            }
        }
        var result = await launch.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget(instance.Id, SunrisePlugin.Kind),
                Identity: input.Offline
                    ? LaunchIdentity.Named(
                        string.IsNullOrWhiteSpace(input.Username) ? "Player" : input.Username)
                    : null,
                AllowLaunch: input.AllowLaunch,
                Offline: input.Offline),
            ct);

        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Launch", result.Approved ? "approved" : "preview"),
        };
        if (result.Started)
            fields.Add(new ResultField("Started", "yes"));
        if (result.ExitCode is { } exit)
            fields.Add(new ResultField("Exit code", exit.ToString()));
        if (result.Refusal is { } refusal)
        {
            fields.Add(new ResultField("Refusal code", refusal.Code));
            fields.Add(new ResultField("Refusal", refusal.Message));
            // The launch workflow carries the ecosystem's underlying failure in the refusal's
            // next-action slot; a surface must show it or the refusal is unactionable.
            if (!string.IsNullOrWhiteSpace(refusal.Next))
                fields.Add(new ResultField("Refusal detail", refusal.Next));
        }
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Diagnostics is { } diagnostics)
            fields.Add(new ResultField("Diagnostics", diagnostics));
        fields.Add(new ResultField(
            "Caveat", result.Caveat ?? SunrisePlugin.LaunchCaveat));
        if (!result.Approved)
            fields.Add(new ResultField("Consent", result.Consent));
        if (result.Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        string? playNext = null;
        if (result.Refusal is not null || !result.Approved)
        {
            playNext = await NextAfterPlayAsync(ct);
            fields.Add(new ResultField("Next", playNext));
        }

        var succeeded = result.Refusal is null && (!result.Approved || result.Successful);
        var view = new SunrisePlayView(
            $"{instance.Name} ({instance.Id})",
            result.Approved ? "approved" : "preview",
            Preview: !result.Approved,
            result.Started,
            result.ExitCode,
            result.Approved ? null : result.Consent,
            result.Refusal?.Code,
            result.Refusal?.Message,
            result.Refusal?.Next,
            result.Error,
            result.Diagnostics,
            result.Caveat ?? SunrisePlugin.LaunchCaveat,
            playNext,
            warnings.ToArray());
        if (!succeeded)
        {
            var failure = result.Refusal is { } launchRefusal
                ? new ProductError(launchRefusal.Code, launchRefusal.Message, launchRefusal.Next)
                : new ProductError(
                    "sunrise.launch-failed",
                    result.Error ?? "The Sunrise launch did not succeed.");
            return new ProductCommandResult(false, fields, view) { Error = failure };
        }
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Sunrise Play", fields), view);
    }

    private async Task<ProductCommandResult> InstallAsync(
        SunriseInstallInput input,
        CancellationToken ct)
    {
        if (installer is null)
            return ProductCommandResult.Failure("This build has no Sunrise installer.");
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "sunrise.install-not-allowed",
                "Installing Sunrise fetches a published build and writes the launcher's Sunrise "
                + "root; pass --allow-network --allow-write to proceed.");
        }
        var sink = new SunriseProgress<SunriseInstallProgress>(
            operationProgress, "sunrise.install", value => (value.Message, value.Fraction));
        SunriseInstallResult result;
        try
        {
            result = await installer.InstallAsync(input.Version, sink, ct);
            sink.Complete($"Installed Sunrise {result.Tag}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            sink.Fail(exception.Message);
            return OperationFailed(
                "sunrise.install-failed", exception,
                input.Version is { } requested
                    ? $"rl sunrise install --build {requested} --allow-network --allow-write"
                    : "rl sunrise install --allow-network --allow-write",
                "install",
                tag: input.Version);
        }
        var next = $"rl sunrise prepare --build {result.Tag} --allow-network --allow-write";
        var fields = new List<ResultField>
        {
            new("Tag", result.Tag),
            new("Directory", result.Directory),
            new("Minecraft", result.Minecraft),
            new("Java", result.JavaMajor.ToString()),
            new("Next", next),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Sunrise installed", fields),
            new SunriseResultView(
                "install", result.Tag, result.Minecraft, result.Directory,
                Resources: null, next));
    }

    private async Task<ProductCommandResult> PrepareAsync(
        SunrisePrepareInput input,
        CancellationToken ct)
    {
        if (!await LicensedAsync(ct).ConfigureAwait(false))
        {
            return Unlicensed(error => new SunriseResultView(
                "prepare", input.Version ?? string.Empty, null, null, null, error.Next));
        }
        if (preparation is null)
            return ProductCommandResult.Failure("This build has no Sunrise preparation pipeline.");
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "sunrise.prepare-not-allowed",
                "Preparing Sunrise downloads Mojang's public files and writes the build's cache "
                + "and resources; pass --allow-network --allow-write to proceed.");
        }
        var tag = input.Version;
        if (string.IsNullOrWhiteSpace(tag))
            tag = (await launcher.VersionsAsync(includeAvailable: false, ct)).Selected;
        if (string.IsNullOrWhiteSpace(tag))
        {
            var error = new ProductError(
                "sunrise.no-build",
                "No Sunrise build is installed.",
                "rl sunrise install --allow-network --allow-write");
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", error.Code),
                    new ResultField("Error", error.Message),
                    new ResultField("Next", error.Next!),
                ],
                new SunriseResultView(
                    "prepare", input.Version ?? string.Empty, null, null, null, error.Next))
            {
                Error = error,
            };
        }
        var sink = new SunriseProgress<SunrisePrepareProgress>(
            operationProgress, "sunrise.prepare", value => (value.Message, value.Fraction));
        SunrisePrepareResult result;
        try
        {
            result = await preparation.PrepareAsync(tag, input.JavaHome, sink, ct);
            sink.Complete($"Prepared Sunrise {result.Version}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            sink.Fail(exception.Message);
            return OperationFailed(
                "sunrise.prepare-failed", exception,
                $"rl sunrise prepare --build {tag} --allow-network --allow-write",
                "prepare",
                tag: tag);
        }
        var next = await PlayHintAsync(ct);
        var fields = new List<ResultField>
        {
            new("Tag", result.Version),
            new("Minecraft", result.Minecraft),
            new("Resources", result.ResourcesDirectory),
            new("Next", next),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Sunrise prepared", fields),
            new SunriseResultView(
                "prepare", result.Version, result.Minecraft, Directory: null,
                result.ResourcesDirectory, next));
    }

    private async Task<ProductCommandResult> SetupAsync(
        SunriseSetupInput input,
        CancellationToken ct)
    {
        if (!await LicensedAsync(ct).ConfigureAwait(false))
        {
            return Unlicensed(error => new SunriseResultView(
                "setup", input.Version ?? string.Empty, null, null, null, error.Next));
        }
        if (installer is null || preparation is null)
            return ProductCommandResult.Failure(
                "This build has no Sunrise installer. Reinstall rl with the shipping Sunrise "
                + "module, then run: " + SunriseGameStatus.SetupCommand);
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Refusal(
                "sunrise.setup-not-allowed",
                "Setting up Sunrise downloads a build and Mojang's public files, then writes the "
                + "launcher's Sunrise root; pass --allow-network --allow-write to proceed.");
        }

        var installSink = new SunriseProgress<SunriseInstallProgress>(
            operationProgress, "sunrise.install", value => (value.Message, value.Fraction));
        SunriseInstallResult installed;
        try
        {
            installed = await installer.InstallAsync(input.Version, installSink, ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            installSink.Fail(exception.Message);
            return OperationFailed(
                "sunrise.setup-failed", exception,
                SunriseGameStatus.SetupCommand + " --allow-network --allow-write",
                "setup",
                tag: input.Version);
        }

        var prepareSink = new SunriseProgress<SunrisePrepareProgress>(
            operationProgress, "sunrise.prepare", value => (value.Message, value.Fraction));
        SunrisePrepareResult prepared;
        try
        {
            prepared = await preparation.PrepareAsync(installed.Tag, input.JavaHome, prepareSink, ct);
            prepareSink.Complete($"Prepared Sunrise {prepared.Version}");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            prepareSink.Fail(exception.Message);
            return OperationFailed(
                "sunrise.setup-failed", exception,
                $"rl sunrise prepare --build {installed.Tag} --allow-network --allow-write",
                "setup",
                tag: installed.Tag);
        }

        var next = await PlayHintAsync(ct);
        var fields = new List<ResultField>
        {
            new("Tag", installed.Tag),
            new("Minecraft", prepared.Minecraft),
            new("Resources", prepared.ResourcesDirectory),
            new("Next", next),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Sunrise ready", fields),
            new SunriseResultView(
                "setup", installed.Tag, prepared.Minecraft, installed.Directory,
                prepared.ResourcesDirectory, next));
    }

    private async Task<string> PlayHintAsync(CancellationToken ct) =>
        await LicensedAsync(ct).ConfigureAwait(false)
            ? SunriseGameStatus.PlayCommand
            : SunriseNotices.LicenseCommand;

    /// <summary>Whether the selected account proves a Minecraft: Java Edition licence via the
    /// official Java session capability.</summary>
    private async Task<bool> LicensedAsync(CancellationToken ct) =>
        sessions is not null && await sessions.CanProvideAsync(ct).ConfigureAwait(false);

    /// <summary>The refusal every licence-gated Sunrise step returns. Sunrise itself and its
    /// preparation consume Minecraft: Java Edition files, so the upstream ownership rule applies
    /// to this launcher too.</summary>
    private static ProductCommandResult Unlicensed(Func<ProductError, object> payload)
    {
        var error = LicenseError();
        return new ProductCommandResult(false,
        [
            new ResultField("Error code", error.Code),
            new ResultField("Refusal", error.Message),
            new ResultField("Next", SunriseNotices.LicenseCommand),
            new ResultField("Then", "rl account use NAME --for sunrise"),
        ], payload(error))
        {
            Error = error,
        };
    }

    private static ProductError LicenseError() => new(
        "sunrise.license-required",
        "Preparing or playing Sunrise needs a Minecraft: Java Edition licence. Sign in with a "
        + "Microsoft account that owns the game, then select it for Sunrise.",
        SunriseNotices.LicenseCommand);

    /// <summary>What to run next after a refused or unapproved Play: the first missing setup step,
    /// or the same Play with the consent flag. A status read failure never hides the refusal.</summary>
    private async Task<string> NextAfterPlayAsync(CancellationToken ct)
    {
        try
        {
            var status = await launcher.StatusAsync(ct);
            var online = sessions is not null && await sessions.CanProvideAsync(ct);
            return SunriseGameStatus.ProseNextCommand(status, online);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return await PlayHintAsync(ct);
        }
    }

    private async Task<ProductCommandResult> CreateAsync(
        SunriseCreateInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Sunrise instance state.");
        var instance = await state.CreateAsync(input.Name, ct);
        var fields = new List<ResultField>
        {
            new("Name", instance.Name),
            new("Id", instance.Id),
            new("Home", instance.Home),
            new("Selected", "yes"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Sunrise instance created", fields),
            LocalView(instance));
    }

    private async Task<ProductCommandResult> ImportAsync(
        SunriseImportInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Sunrise instance state.");
        var kind = string.IsNullOrWhiteSpace(input.Kind) ? "pack" : input.Kind.Trim().ToLowerInvariant();
        if (kind is not ("port" or "pack"))
            return ProductCommandResult.Failure("--kind must be 'port' or 'pack'.");
        var instance = await state.ImportAsync(input.Name, input.From, kind, ct);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Name", instance.Name),
                new ResultField("Id", instance.Id),
                new ResultField("Kind", instance.Kind),
                new ResultField("Home", instance.Home),
            ],
            new SunriseImportView(instance.Id, instance.Name, instance.Kind, instance.Home));
    }

    private async Task<ProductCommandResult> ServerCommandAsync(CancellationToken ct)
    {
        var status = await launcher.StatusAsync(ct);
        var tag = status.Versions.Selected;
        if (string.IsNullOrWhiteSpace(tag))
        {
            var error = new ProductError(
                "sunrise.no-build",
                "No Sunrise build is installed.",
                "rl sunrise install --allow-network --allow-write");
            return new ProductCommandResult(
                false,
                [
                    new ResultField("Error code", error.Code),
                    new ResultField("Error", error.Message),
                    new ResultField("Next", error.Next!),
                ],
                new SunriseServerCommandView(string.Empty, string.Empty))
            {
                Error = error,
            };
        }
        var executable = Path.Combine(
            launcher.Executable, "versions", tag, "sunrise-server");
        if (!File.Exists(executable))
        {
            var error = new ProductError(
                "sunrise.server-missing",
                $"Sunrise server entrypoint '{executable}' is not installed.");
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", error.Code), new ResultField("Error", error.Message)],
                new SunriseServerCommandView(executable, tag))
            {
                Error = error,
            };
        }
        return new ProductCommandResult(
            true,
            [
                new ResultField("Command", executable),
                new ResultField("Build", tag),
                new ResultField("Started", "no (server start is a manual action)"),
            ],
            new SunriseServerCommandView(executable, tag));
    }

    private async Task<ProductCommandResult> SelectAsync(
        SunriseSelectInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Sunrise instance state.");
        var instance = await state.SelectAsync(input.Instance, ct);
        return new ProductCommandResult(
            true,
            [new ResultField("Selected", $"{instance.Name} ({instance.Id})")],
            LocalView(instance));
    }

    private async Task<ProductCommandResult> RemoveAsync(
        SunriseRemoveInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Sunrise instance state.");
        var removed = await state.RemoveAsync(input.Instance, ct);
        return removed
            ? new ProductCommandResult(
                true,
                [new ResultField("Removed", input.Instance)],
                new SunriseRemoveView(input.Instance, true))
            : ProductCommandResult.Failed(new ProductError(
                "sunrise.instance-not-found",
                $"No Sunrise instance '{input.Instance}'."));
    }

    private async Task<ProductCommandResult> VersionsAsync(
        SunriseVersionsInput input,
        CancellationToken ct)
    {
        if (input.Available && !input.AllowNetwork)
        {
            return ProductCommandResult.Refusal(
                "sunrise.network-not-allowed",
                "Listing published Sunrise builds reads the GitHub release feed; pass "
                + "--allow-network to proceed.");
        }
        var versions = await launcher.VersionsAsync(input.Available, ct);
        if (versions.Entries.Count == 0)
            return ProductCommandResult.Success(
                "Versions",
                input.Available ? "Sunrise published none" : "none installed")
                with { Payload = new SunriseVersionList([], versions.Selected) };

        var fields = versions.Entries
            .Select(version => new ResultField(
                version.Tag,
                version.Installed
                    ? "installed"
                    : version.AvailableHere ? "available" : "no build for this platform"))
            .ToArray();
        var view = ProductPresentation.Table(
            input.Available ? "Sunrise releases" : "Installed Sunrise builds",
            [" ", "Tag", "Date", "State"],
            versions.Entries.Select(version => new[]
            {
                ProductPresentation.Cell(
                    string.Equals(version.Tag, versions.Selected, StringComparison.Ordinal)
                        ? "\u25cf"
                        : " ",
                    Emphasis.Accent),
                ProductPresentation.Cell(version.Tag),
                ProductPresentation.Cell(version.Date, Emphasis.Muted),
                ProductPresentation.Cell(
                    version.Installed
                        ? "installed"
                        : version.AvailableHere ? "available" : "no build",
                    version.Installed ? Emphasis.Positive : Emphasis.Neutral),
            }));
        var payload = new SunriseVersionList(
            versions.Entries.Select(version => new SunriseVersionView(
                version.Tag,
                version.Name,
                version.Date,
                version.Installed,
                version.AvailableHere,
                version.Prerelease,
                string.Equals(version.Tag, versions.Selected, StringComparison.Ordinal)))
                .ToArray(),
            versions.Selected);
        return new RichProductResult(true, fields, view, payload);
    }

    private async Task<ProductCommandResult> AccountsAsync(CancellationToken ct)
    {
        var platform = sessions is not null && await sessions.CanProvideAsync(ct);
        var message = platform
            ? "selected Microsoft account with a Mojang session; ready for Play"
            : "no Microsoft account that owns Minecraft: Java Edition is selected in rl; "
                + "prepare and Play are unavailable until: " + SunriseNotices.LicenseCommand;
        // The adapter reads the platform session's availability, not the account record, so it has
        // no account id to name here; resolving one would acquire a token this read-only command
        // must not need. A surface reads the id from the account commands instead.
        return ProductCommandResult.Success("Account", message)
            with { Payload = new SunriseAccountView(platform, AccountId: null, message) };
    }

    private async Task<ProductCommandResult> PacksAsync(
        SunrisePacksInput input,
        CancellationToken ct)
    {
        var instance = await SunriseResolver.ResolveAsync(launcher, input.Instance, ct);
        var packs = Directory.Exists(instance.Home)
            ? Directory.EnumerateFiles(instance.Home, "*", SearchOption.AllDirectories)
                .Where(file => Path.GetExtension(file) is ".smodpack" or ".pack" or ".zip")
                .Select(file => new SunrisePackView(
                    Path.GetFileNameWithoutExtension(file),
                    file,
                    new FileInfo(file).Length))
                .OrderBy(pack => pack.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray()
            : [];
        var fields = packs
            .Select(pack => new ResultField(pack.Name, $"{pack.Bytes} bytes; {pack.Path}"))
            .ToArray();
        if (fields.Length == 0)
            fields = [new ResultField("Packs", "none")];
        return new ProductCommandResult(true, fields, new SunrisePackList(packs));
    }

    private async Task<ProductCommandResult> ModsAsync(
        SunriseModsInput input,
        CancellationToken ct)
    {
        var instance = await SunriseResolver.ResolveAsync(launcher, input.Instance, ct);
        var mods = await launcher.ModsAsync(instance.Id, ct);
        if (mods.Count == 0)
        {
            return ProductCommandResult.Success(
                "Mods",
                $"{instance.Name} has no .smod content in its sunrise-mods or "
                + "sunrise-native-mods folder.")
                with { Payload = new SunriseModList(instance.Id, []) };
        }

        var fields = mods
            .Select(mod => new ResultField($"{mod.Title} ({mod.Slug})", $"{mod.Version}, {mod.Source}"))
            .ToArray();
        var view = ProductPresentation.Table(
            $"Sunrise mods — {instance.Name}",
            ["Title", "Version", "Source", "Slug", "File"],
            mods.Select(mod => new[]
            {
                ProductPresentation.Cell(mod.Title),
                ProductPresentation.Cell(mod.Version),
                ProductPresentation.Cell(mod.Source, Emphasis.Muted),
                ProductPresentation.Cell(mod.Slug, Emphasis.Muted),
                ProductPresentation.Cell(mod.File, Emphasis.Muted),
            }));
        return new RichProductResult(
            true, fields, view,
            new SunriseModList(
                instance.Id,
                mods.Select(mod => new SunriseModView(
                    mod.Title, mod.Slug, mod.Version, mod.Source, mod.File)).ToArray()));
    }

    /// <summary>Projects a launcher-owned local instance record onto the shared payload shape.</summary>
    private static SunriseInstanceView LocalView(SunriseLocalInstance instance) => new(
        instance.Id,
        instance.Name,
        instance.Kind,
        instance.Home,
        Icon: null,
        Group: null,
        instance.Selected,
        Version: string.Empty,
        VersionLabel: null,
        Minecraft: null,
        Loader: null,
        JavaHome: null,
        MemoryMiB: null,
        JvmArguments: null,
        Window: null,
        PlayedSeconds: 0,
        LastPlayedMilliseconds: null);

    /// <summary>Projects one local Sunrise instance onto the payload shape every Sunrise surface
    /// reads. <c>Version</c> is the display version the flat fields already show; the pinned tag and
    /// its human label keep their own source properties.</summary>
    private static SunriseInstanceView View(
        SunriseInstance instance,
        LauncherInstanceActivity? activity) => new(
        instance.Id,
        instance.Name,
        instance.Kind,
        instance.Home,
        instance.Icon,
        instance.Group,
        instance.Selected,
        instance.SunriseVersion,
        instance.VersionLabel,
        instance.Java?.Minecraft,
        instance.Java?.Loader,
        instance.Java?.Home,
        instance.Java?.MemoryMiB is { } memory ? (int)memory : null,
        instance.Java?.JvmArguments,
        instance.Java?.Window,
        activity?.PlayedSeconds ?? 0,
        activity?.LastPlayedAt?.ToUnixTimeMilliseconds());

    private static IReadOnlyList<ResultField> Fields(
        SunriseInstance instance,
        LauncherInstanceActivity? activity)
    {
        var fields = new List<ResultField>
        {
            new("Name", instance.Name),
            new("Id", instance.Id),
            new("Kind", instance.Kind),
            new("Home", instance.Home),
            new("Version", instance.SunriseVersion),
            new("Group", instance.Group),
            new("Icon", instance.Icon),
            new("Selected", instance.Selected ? "yes" : "no"),
            new("Played", Played(activity)),
            new("Last played", activity?.LastPlayedAt is { } lastPlayed
                ? lastPlayed.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")
                : null),
        };
        if (instance.Java is { } java)
        {
            fields.Add(new ResultField("Minecraft", java.Minecraft));
            fields.Add(new ResultField("Loader", java.Loader));
            fields.Add(new ResultField("Java home", java.Home));
            fields.Add(new ResultField("Memory MiB", java.MemoryMiB?.ToString()));
            fields.Add(new ResultField("JVM arguments", java.JvmArguments));
            fields.Add(new ResultField("Window", java.Window));
        }
        return fields;
    }

    /// <summary>Projects the shared play ledger onto one instance's activity, matching the
    /// platform's GameStatusPlayProjection rules.</summary>
    private static LauncherInstanceActivity? Activity(GameStats? play, string instanceId)
    {
        if (play is null)
            return null;
        var stats = play.Instances.FirstOrDefault(entry =>
            string.Equals(entry.InstanceId, instanceId, StringComparison.Ordinal));
        var session = play.CurrentSession;
        var running = session is not null && session.Running
            && string.Equals(session.InstanceId, instanceId, StringComparison.Ordinal);
        if (stats is null && !running)
            return null;
        return new LauncherInstanceActivity(
            running,
            running ? session!.SessionId : null,
            running ? session!.StartedAt : null,
            stats?.TotalSeconds ?? 0,
            stats?.LastPlayedAt);
    }

    /// <summary>Builds the machine failure for a failed install/prepare step without dropping the
    /// content layer's stable cause code, and names the command that retries it.</summary>
    private static ProductCommandResult OperationFailed(
        string code,
        Exception exception,
        string next,
        string operation,
        string? tag = null,
        string? minecraft = null,
        string? directory = null,
        string? resources = null)
    {
        IReadOnlyDictionary<string, string>? details = exception is ContentException content
            ? new Dictionary<string, string>(StringComparer.Ordinal) { ["cause"] = content.Code }
            : null;
        var error = new ProductError(code, exception.Message, next, details);
        return new ProductCommandResult(
            false,
            [
                new ResultField("Error code", error.Code),
                new ResultField("Error", error.Message),
                new ResultField("Next", next),
            ],
            new SunriseResultView(operation, tag ?? string.Empty, minecraft, directory, resources, next))
        {
            Error = error,
        };
    }

    private static string Played(LauncherInstanceActivity? activity) =>
        DisplayText.Playtime(activity?.PlayedSeconds ?? 0);
}

/// <summary>Projects Sunrise install/prepare reports onto the shared live progress contract. A
/// missing sink (for example under <c>--json</c>) is a no-op, so no human text contaminates the
/// machine-readable envelope.</summary>
internal sealed class SunriseProgress<T>(
    IProgress<OperationProgress>? sink,
    string operationId,
    Func<T, (string Message, double Fraction)> project) : IProgress<T>
{
    private bool _finished;
    private double _fraction;

    public void Report(T value)
    {
        if (sink is null || _finished)
            return;
        var (message, fraction) = project(value);
        // Keep the line open even at 100%: setup runs install and prepare through the same
        // ConsoleOperationProgress, and that view terminates after its first terminal report.
        _fraction = Math.Clamp(fraction, 0, 1);
        Emit(message, _fraction, OperationStatus.Running);
    }

    public void Complete(string message)
    {
        if (sink is null || _finished)
            return;
        Emit(message, 1, OperationStatus.Succeeded);
        _finished = true;
    }

    public void Fail(string message)
    {
        if (sink is null || _finished)
            return;
        Emit(message, _fraction, OperationStatus.Failed);
        _finished = true;
    }

    private void Emit(string message, double fraction, OperationStatus status) =>
        sink!.Report(new OperationProgress(
            operationId,
            status,
            operationId,
            message,
            Math.Clamp(fraction, 0, 1),
            0,
            0,
            0,
            0));
}

/// <summary>Completion over Sunrise's local instance list; a missing state file is an empty menu,
/// never a broken shell completion.</summary>
internal sealed class SunriseInstanceListing(ISunriseLauncher launcher) : ISunriseInstanceListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        try
        {
            var instances = await launcher.InstancesAsync(ct);
            return instances.Select(instance => new CompletionCandidate(
                instance.Id,
                $"{instance.Name} — {instance.Kind}, {instance.SunriseVersion}"
                + (instance.Selected ? ", selected" : string.Empty))).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }
}
