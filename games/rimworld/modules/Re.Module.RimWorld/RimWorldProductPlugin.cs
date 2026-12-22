using System.Globalization;
using Re.GameKit;
using Re.Abi;
using Re.Application.Launching;
using Re.Eco.RimWorld;
using Re.Module.Sdk;
using Re.Product;
using Re.Steam;
using Re.Vocab.Core;

namespace Re.Module.RimWorld;

/// <summary>Registers the RimWorld operations and command declarations the GUI reads, plus the
/// kernel surfaces its ecosystem exposes: the storage boundary every write is checked against, the
/// reconcilable that converges <c>ModsConfig.xml</c> on a stored profile, and the native launch
/// description the shared launch workflow supervises. The plugin has no terminal code: every use
/// case returns flat fields plus the typed payload contract.</summary>
internal sealed class RimWorldProductPlugin(
    RimWorldWorkspace workspace,
    RimWorldStorage storage,
    RimWorldPlan plan,
    RimWorldLaunch launch,
    ILaunchWorkflow? launchWorkflow = null,
    RimWorldWorkshopCatalog? workshopCatalog = null,
    IGameLaunchGate? launchGate = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.rimworld");

    public void Configure(IPluginBuilder builder)
    {
        // One local install is one subject. Its reconcile verb is the profile named by the subject
        // id, which is the same plan `rl rimworld profiles apply` runs. A launch names the install
        // itself and goes through the shared workflow, whose kernel session grants exactly the
        // storage boundary this provider declares.
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                RimWorldSubject.Kind,
                [Aspects.Reconcilable, Aspects.Launchable],
                DisplayName: "RimWorld install"));

        builder.Export<IRimWorldOperations>(_ =>
            new RimWorldOperations(workspace, launch, launchWorkflow, workshopCatalog, launchGate));
        builder.Export<IStorageBoundaryProvider>(_ => storage);
        builder.Export<IReconcilable>(_ => plan);
        builder.Export<ILaunchable>(_ => launch);
        builder.AddCommandsFromAssembly(
            typeof(RimWorldProductPlugin).Assembly,
            typeof(IRimWorldOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns RimWorld workspace facts and actions into the shared product result shape.</summary>
internal sealed class RimWorldOperations(
    RimWorldWorkspace workspace,
    RimWorldLaunch launch,
    ILaunchWorkflow? launchWorkflow = null,
    RimWorldWorkshopCatalog? workshopCatalog = null,
    IGameLaunchGate? launchGate = null) : IRimWorldOperations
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
                ("rimworld.status", RimWorldStatusInput) => Status(),
                ("rimworld.setup", RimWorldSetupInput value) => Setup(value),
                ("rimworld.play", RimWorldPlayInput value) => await PlayAsync(value, ct)
                    .ConfigureAwait(false),
                ("rimworld.mods.list", RimWorldModsListInput value) => Mods(value),
                ("rimworld.mods.search", RimWorldModsSearchInput value) => Search(value),
                ("rimworld.mods.enable", RimWorldModsToggleInput value) => Toggle(value, true),
                ("rimworld.mods.disable", RimWorldModsToggleInput value) => Toggle(value, false),
                ("rimworld.mods.sort", RimWorldSortInput value) => Sort(value),
                ("rimworld.mods.validate", RimWorldValidateInput) => Validate(),
                ("rimworld.mods.deps", RimWorldModsDepsInput value) => Dependencies(value),
                ("rimworld.mods.import", RimWorldImportInput value) =>
                    await ImportAsync(value, ct).ConfigureAwait(false),
                ("rimworld.mods.install", RimWorldWorkshopInstallInput value) =>
                    await InstallWorkshopAsync(value, ct),
                ("rimworld.mods.update", RimWorldWorkshopUpdateInput value) =>
                    await UpdateWorkshopAsync(value, ct),
                ("rimworld.mods.outdated", RimWorldWorkshopOutdatedInput value) =>
                    await OutdatedWorkshopAsync(value, ct).ConfigureAwait(false),
                ("rimworld.mods.verify", RimWorldWorkshopVerifyInput) => VerifyWorkshop(),
                ("rimworld.profiles.list", RimWorldProfilesListInput) => Profiles(),
                ("rimworld.profiles.save", RimWorldProfileSaveInput value) => SaveProfile(value),
                ("rimworld.profiles.apply", RimWorldProfileApplyInput value) => ApplyProfile(value),
                ("rimworld.profiles.delete", RimWorldProfileDeleteInput value) => DeleteProfile(value),
                ("rimworld.profiles.export", RimWorldProfileExportInput value) =>
                    await ExportProfileAsync(value, ct).ConfigureAwait(false),
                ("rimworld.profiles.import", RimWorldProfileImportInput value) =>
                    await ImportProfileAsync(value, ct).ConfigureAwait(false),
                ("rimworld.rules.list", RimWorldRulesListInput value) => RulesList(value),
                ("rimworld.rules.import", RimWorldRulesImportInput value) =>
                    await ImportRulesAsync(value, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"RimWorld operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private ProductCommandResult Status()
    {
        var status = workspace.Status();
        var fields = new List<ResultField>
        {
            new("Game", status.GameDir is null ? "not found" : DisplayText.Home(status.GameDir)),
            new("Config", DisplayText.Home(status.ConfigDir)),
            new("Version", status.Version ?? "unknown"),
            new("Install", status.InstallSource),
            new("Mods", $"{status.ModCount} installed, {status.ActiveCount} active"),
            new("DLC", DlcText(status)),
            new("Mods config", status.ModsConfigPresent ? "present" : "missing"),
            new("Load order", status.LoadOrderClean ? "clean" : "needs sort"),
            new("Rules", status.RulesApplied.ToString(CultureInfo.InvariantCulture)),
            new("Workshop updates", status.OutdatedWorkshopItems.ToString(CultureInfo.InvariantCulture)),
            new("Warnings", status.SortDiagnostics.Count(item => item.Severity != "info")
                .ToString(CultureInfo.InvariantCulture)),
            new("Running", status.GameRunning ? "yes" : "no"),
            new("Steam", status.SteamFound ? "found" : "not found"),
            new("Next", status.Next),
        };
        var sections = new List<FetchSection>
        {
            new(
                "RimWorld",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Path,
                        "Game",
                        status.GameDir is null ? "not found" : DisplayText.Home(status.GameDir),
                        status.Found ? Emphasis.Neutral : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Version, "Version", status.GameVersion ?? "unknown"),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "Install",
                        status.Found ? status.InstallSource : "not found",
                        status.Found ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Data, "Config", DisplayText.Home(status.ConfigDir)),
                ]),
            new("DLC", DlcFacts(status)),
            new(
                "Mods",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Mods,
                        "Installed",
                        status.ModCount.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Fact(
                        FetchIcon.State,
                        "Active",
                        status.ActiveCount.ToString(CultureInfo.InvariantCulture),
                        status.ActiveCount > 0 ? Emphasis.Positive : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Installed,
                        "Config",
                        status.ModsConfigPresent ? "present" : "missing",
                        status.ModsConfigPresent ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(
                        FetchIcon.Loader,
                        "Load order",
                        status.LoadOrderClean ? "clean" : "needs sort",
                        status.LoadOrderClean ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(
                        FetchIcon.Loader,
                        "Rules",
                        status.RulesApplied.ToString(CultureInfo.InvariantCulture),
                        status.RulesApplied > 0 ? Emphasis.Accent : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Installed,
                        "Workshop updates",
                        status.OutdatedWorkshopItems.ToString(CultureInfo.InvariantCulture),
                        status.OutdatedWorkshopItems > 0 ? Emphasis.Warning : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Warning,
                        "Warnings",
                        status.SortDiagnostics.Count(item => item.Severity != "info")
                            .ToString(CultureInfo.InvariantCulture),
                        status.SortDiagnostics.Any(item => item.Severity != "info")
                            ? Emphasis.Warning
                            : Emphasis.Muted),
                    ProductPresentation.Fact(
                        FetchIcon.Warning,
                        "Running",
                        status.GameRunning ? "game is running" : "no",
                        status.GameRunning ? Emphasis.Warning : Emphasis.Muted),
                ]),
        };
        var view = ProductPresentation.Fetch(
            $"RimWorld @ {status.GameVersion ?? "not found"}",
            new FetchEmblem("RimWorld", "rimworld"),
            sections,
            status.Next,
            RimWorldLogo.Art);
        return new FetchProductResult(true, fields, view, status);
    }

    private static string DlcText(RimWorldStatus status)
    {
        var installed = status.Dlc.Where(item => item.ContentPresent).ToArray();
        var missing = status.Dlc.Count(item => item.SteamRecorded && !item.ContentPresent);
        if (installed.Length == 0 && missing == 0)
            return "none detected";
        var text = $"{installed.Length} installed";
        if (installed.Length > 0)
            text += $" ({string.Join(", ", installed.Select(item => item.Name))})";
        if (missing > 0)
            text += $"; {missing} missing";
        return text;
    }

    private static IReadOnlyList<FetchFact> DlcFacts(RimWorldStatus status)
    {
        if (status.Dlc.Count == 0)
        {
            return
            [
                ProductPresentation.Fact(
                    FetchIcon.Package, "DLC", "none detected", Emphasis.Muted),
            ];
        }

        return status.Dlc
            .Select(item => ProductPresentation.Fact(
                item.ContentPresent ? FetchIcon.Installed : FetchIcon.Warning,
                item.Name,
                DlcValue(item),
                DlcTone(item)))
            .ToArray();
    }

    private static string DlcValue(RimWorldDlcContent item) => item switch
    {
        { SteamRecorded: true, ContentPresent: true } =>
            $"installed; Steam app {item.SteamAppId}",
        { SteamRecorded: true } => $"Steam app {item.SteamAppId}; content missing",
        { ContentPresent: true } => "content present; no Steam app id",
        _ => "not installed",
    };

    private static Emphasis DlcTone(RimWorldDlcContent item) =>
        item.SteamRecorded && !item.ContentPresent
            ? Emphasis.Warning
            : item.ContentPresent ? Emphasis.Positive : Emphasis.Muted;

    private ProductCommandResult Setup(RimWorldSetupInput input)
    {
        var view = workspace.Setup(input.GameDir, input.ConfigDir, input.Clear);
        var fields = new List<ResultField>
        {
            new("Game", view.GameDir is null ? "not set" : DisplayText.Home(view.GameDir)),
            new("Config", view.ConfigDir is null ? "not set" : DisplayText.Home(view.ConfigDir)),
            new("Cleared", view.Cleared ? "yes" : "no"),
            new("Settings", DisplayText.Home(view.SettingsFile)),
            new("Next", "rl rimworld status"),
        };
        if (!string.IsNullOrWhiteSpace(view.Note))
            fields.Add(new ResultField("Note", view.Note));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld setup saved", fields),
            view);
    }

    private async Task<ProductCommandResult> PlayAsync(
        RimWorldPlayInput input,
        CancellationToken ct)
    {
        if (input.Sort && input.AllowLaunch)
        {
            try
            {
                var status = workspace.Status();
                if (!status.Found)
                    return PlayFailure("rimworld.not-found", status.Detail ?? "RimWorld was not found.");
                if (!status.LoadOrderClean)
                    workspace.ApplySort(force: false);
            }
            catch (InvalidOperationException exception)
            {
                return PlayFailure("rimworld.sort-refused", exception.Message);
            }
        }
        var install = workspace.ResolveInstall();
        var arguments = RimWorldLaunch.ParseArguments(input.Args);
        // Discovery resolves a 1.7 executable inside a bundle or a nested GOG content directory;
        // the install overload keeps the working area and entrypoint on the same layout.
        var executable = RimWorldLaunch.FindExecutable(install);

        var warnings = new List<string>();
        if (launchGate is not null && input.AllowLaunch)
        {
            LaunchGateDecision decision;
            try
            {
                decision = await launchGate
                    .PrepareLaunchAsync(
                        RimWorldGameStatus.EcosystemId, ContentInstanceIds.Single, ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return PlayFailure("rimworld.launch-gate-failed", exception.Message);
            }
            warnings.AddRange(decision.Warnings);
            if (!decision.Allowed)
            {
                var gateNext = string.IsNullOrWhiteSpace(decision.Next)
                    ? "rl rimworld status"
                    : decision.Next;
                var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
                    ? "The platform launch gate blocked this launch."
                    : decision.BlockingReason;
                var failure = new ProductError(
                    "rimworld.launch-blocked", reason, gateNext);
                return PlayResult(
                    new RimWorldPlayResult(
                        "play",
                        Preview: false,
                        Launched: false,
                        Program: null,
                        arguments,
                        SteamFallback: null,
                        Error: failure.Message)
                    {
                        Next = gateNext,
                    },
                    warnings) with
                {
                    Error = failure,
                };
            }
        }

        // A Steam-owned install can be handed to the client on request, and must be when no native
        // executable exists. That handoff is external; every native start goes through the shared
        // workflow below.
        if (input.Steam || (executable is null && install.FromSteam))
        {
            var steam = await workspace
                .LaunchViaSteamAsync(input.AllowLaunch, arguments, ct)
                .ConfigureAwait(false);
            return PlayResult(steam, warnings);
        }

        if (launchWorkflow is null)
        {
            return await UnsupervisedPlayAsync(input.AllowLaunch, arguments, warnings, ct)
                .ConfigureAwait(false);
        }

        ApplicationLaunchResult launched;
        try
        {
            launched = await launchWorkflow.LaunchAsync(
                new ApplicationLaunchRequest(
                    new LaunchTarget(RimWorldSubject.InstallId, RimWorldSubject.Kind),
                    AllowLaunch: input.AllowLaunch,
                    Arguments: arguments),
                ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PlayFailure("rimworld.launch-failed", exception.Message);
        }

        return PlayResult(launched, warnings);
    }

    /// <summary>Previews the exact native invocation when no shared launch workflow is composed,
    /// but never starts a process: the old direct start is gone, so an approved launch is refused
    /// rather than bypassing the kernel.</summary>
    private async Task<ProductCommandResult> UnsupervisedPlayAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        IReadOnlyList<string> warnings,
        CancellationToken ct)
    {
        LaunchDescription description;
        try
        {
            description = await launch.DescribeAsync(
                new EntityRef(RimWorldSubject.Kind, RimWorldSubject.InstallId),
                new LaunchRequest(Identity: null, Arguments: arguments),
                ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return PlayFailure("rimworld.launch-refused", exception.Message);
        }

        if (allowLaunch)
        {
            return PlayFailure(
                "rimworld.launch-unavailable",
                "The supervised launch workflow is not available in this composition, so nothing "
                + "was started.");
        }

        return PlayResult(new RimWorldPlayResult(
            "play",
            Preview: true,
            Launched: false,
            description.Executable,
            description.Arguments,
            SteamFallback: null,
            Error: null), warnings);
    }

    private static ProductCommandResult PlayResult(
        ApplicationLaunchResult launched,
        IReadOnlyList<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(launched);
        var description = launched.Preview?.Description;
        var program = description?.Executable;
        var arguments = description?.Arguments ?? [];
        var error = launched.Refusal?.Message ?? launched.Error;
        if (error is null && launched.Started && !launched.Successful)
            error = "RimWorld exited unsuccessfully.";
        var preview = !launched.Approved && launched.Refusal is null && !launched.Started;
        var result = new RimWorldPlayResult(
            "play",
            preview,
            launched.Started,
            program,
            arguments,
            SteamFallback: null,
            error);
        var rendered = PlayResult(result, warnings);
        if (error is null)
            return rendered;
        return rendered with
        {
            Error = launched.Refusal is { } refusal
                ? new ProductError(refusal.Code, refusal.Message, refusal.Next)
                : new ProductError("rimworld.launch-failed", error),
        };
    }

    private static ProductCommandResult PlayResult(
        RimWorldPlayResult result,
        IReadOnlyList<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var view = new RimWorldPlayView(
            result.Action,
            result.Preview,
            result.Launched,
            result.Program,
            result.Arguments,
            result.SteamFallback,
            result.Error)
        {
            Warnings = warnings?.ToArray() ?? [],
            Next = result.Next,
        };
        var fields = new List<ResultField>
        {
            new("Launch", result.Preview ? "preview" : result.Launched ? "started" : "refused"),
        };
        if (!string.IsNullOrWhiteSpace(result.Program))
            fields.Add(new ResultField("Program", result.Program));
        if (result.Arguments.Count > 0)
            fields.Add(new ResultField("Arguments", string.Join(' ', result.Arguments)));
        if (!string.IsNullOrWhiteSpace(result.SteamFallback))
            fields.Add(new ResultField("Steam fallback", result.SteamFallback));
        if (!string.IsNullOrWhiteSpace(result.Error))
            fields.Add(new ResultField("Error", result.Error));
        if (warnings is { Count: > 0 })
            fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", result.Next));
        var succeeded = result.Preview ? result.Error is null : result.Launched;
        return new ProductCommandResult(succeeded, fields, view);
    }

    private static ProductCommandResult PlayFailure(string code, string diagnostic) =>
        new(false, [new ResultField("Error code", code), new ResultField("Error", diagnostic)])
        {
            Error = new ProductError(code, diagnostic),
        };

    private ProductCommandResult Mods(RimWorldModsListInput input)
    {
        var view = workspace.ListMods(input.All);
        return ModsResult(view, input.All ? "RimWorld mods" : "Active RimWorld mods");
    }

    private ProductCommandResult Search(RimWorldModsSearchInput input)
    {
        var view = workspace.ListMods(includeInactive: true, input.Query, input.Limit);
        return ModsResult(view, $"RimWorld mods matching '{input.Query}'");
    }

    private ProductCommandResult Toggle(RimWorldModsToggleInput input, bool enabled)
    {
        var ids = input.Mods
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Length == 0)
            return ProductCommandResult.Failure("Name at least one package id to change.");
        var view = workspace.SetActive(ids, enabled);
        var fields = new List<ResultField>
        {
            new(enabled ? "Enabled" : "Disabled", string.Join(", ", ids)),
            new("Active", view.Mods.Count(mod => mod.Active).ToString(CultureInfo.InvariantCulture)),
            new("Next", "rl rimworld mods sort"),
        };
        if (view.AutoEnabled.Count > 0)
            fields.Add(new ResultField(
                "Dependencies enabled", string.Join(", ", view.AutoEnabled)));
        foreach (var warning in view.Warnings)
            fields.Add(new ResultField(warning.Code, warning.Message));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(
                enabled ? "RimWorld mods enabled" : "RimWorld mods disabled",
                fields),
            view);
    }

    private async Task<ProductCommandResult> InstallWorkshopAsync(
        RimWorldWorkshopInstallInput input,
        CancellationToken ct)
    {
        var ids = new List<ulong>();
        var rejected = new List<string>();
        foreach (var raw in input.Ids.Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (RimWorldWorkshopCatalog.TryParseId(raw, out var id))
                ids.Add(id);
            else
                rejected.Add(raw);
        }
        if (rejected.Count > 0)
        {
            return ProductCommandResult.Failure(
                "Not a Workshop id or link: " + string.Join(", ", rejected));
        }
        if (ids.Count == 0)
            return ProductCommandResult.Failure("Name at least one Workshop id or link.");

        var catalog = workshopCatalog ?? new RimWorldWorkshopCatalog();
        RimWorldWorkshopExpansion expansion;
        try
        {
            expansion = await catalog.ExpandAsync(ids, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        var expandedIds = expansion.Files.Count > 0 ? expansion.Files.ToArray() : ids.ToArray();

        RimWorldWorkshopResolution resolution;
        try
        {
            resolution = await catalog.ResolveAsync(expandedIds, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }

        var known = resolution.Entries.Select(entry => entry.Id).ToHashSet();
        var resolvable = expandedIds
            .Where(id => known.Contains(id) || resolution.Warnings.Count == 0)
            .ToArray();

        RimWorldWorkshopInstall installed;
        try
        {
            installed = await workspace
                .InstallWorkshopWithDependenciesAsync(
                    resolvable, input.AllowLaunch, input.Deps, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }

        var warnings = expansion.Warnings
            .Concat(resolution.Warnings)
            .Concat(installed.Warnings)
            .ToList();
        var packageIds = installed.Installed
            .Select(item => item.PackageId)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        RimWorldModsView view;
        if (input.Enable && packageIds.Length > 0)
        {
            try
            {
                view = workspace.SetActive(packageIds, enabled: true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return ProductCommandResult.Failure(
                    string.Join(", ", packageIds) + " downloaded but could not be enabled: "
                    + exception.Message);
            }
        }
        else
        {
            view = workspace.ListMods(includeInactive: true);
        }
        warnings.AddRange(view.Warnings.Select(warning => warning.Message));

        var fields = new List<ResultField>
        {
            new("Installed", string.Join(", ", packageIds)),
            new("Recorded", workspace.Workshop.RecordPath),
            new("Collections", expansion.Collections.Count.ToString(CultureInfo.InvariantCulture)),
            new("Dependencies", input.Deps ? "requested" : "not requested"),
            new("Enabled", input.Enable ? "yes" : "no"),
            new("Next", packageIds.Length > 0 && !input.Enable
                ? "rl rimworld mods enable " + string.Join(",", packageIds)
                : "rl rimworld mods sort"),
        };
        if (installed.Handoff is { } handoff)
        {
            fields.Add(new ResultField(
                "Steam", handoff.Started ? "accepted" : RimWorldSteamHandoff.ErrorText(handoff)));
        }
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld Workshop install", fields),
            view);
    }

    private async Task<ProductCommandResult> UpdateWorkshopAsync(
        RimWorldWorkshopUpdateInput input,
        CancellationToken ct)
    {
        RimWorldWorkshopInstall result;
        try
        {
            result = input.Online
                ? await workspace.Workshop.UpdateAsync(
                        workspace.ListMods(includeInactive: true).Mods,
                        online: true,
                        input.AllowLaunch,
                        ct)
                    .ConfigureAwait(false)
                : await workspace.Workshop.UpdateAsync(input.AllowLaunch, ct)
                    .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }

        if (result.Record is { } record)
            workspace.SaveWorkshopRecord(record);

        var view = workspace.ListMods(includeInactive: true);
        var fields = new List<ResultField>
        {
            new("Check", input.Online ? "online" : "recorded"),
            new("Refreshed", result.Refreshed.Count.ToString(CultureInfo.InvariantCulture)),
            new("Updated", string.Join(", ", result.Installed.Select(item => item.PackageId))),
            new("Next", "rl rimworld mods sort"),
        };
        foreach (var warning in result.Warnings)
            fields.Add(new ResultField("Warning", warning));
        if (result.Refreshed.Count == 0 && result.Installed.Count == 0)
            fields.Add(new ResultField("Summary", "Every checked Workshop item is current."));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld Workshop update", fields),
            view);
    }

    private async Task<ProductCommandResult> OutdatedWorkshopAsync(
        RimWorldWorkshopOutdatedInput input,
        CancellationToken ct)
    {
        RimWorldWorkshopReport report;
        try
        {
            report = input.Online
                ? await workspace.Workshop.CheckAsync(
                        workspace.ListMods(includeInactive: true).Mods,
                        online: true,
                        ct)
                    .ConfigureAwait(false)
                : workspace.Workshop.Outdated();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }

        var view = workspace.ListMods(includeInactive: true);
        var fields = new List<ResultField>
        {
            new("Check", report.CheckedOnline ? "online" : "recorded"),
            new("Recorded", report.Items.Count.ToString(CultureInfo.InvariantCulture)),
            new("Updates", report.Updates.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var update in report.Updates)
        {
            fields.Add(new ResultField(
                update.Name,
                update.PackageId + ": " + update.Recorded.ToString(CultureInfo.InvariantCulture)
                + " -> " + update.Current.ToString(CultureInfo.InvariantCulture)));
        }
        foreach (var warning in report.Warnings)
            fields.Add(new ResultField("Warning", warning));
        if (report.Updates.Count == 0)
            fields.Add(new ResultField(
                "Summary",
                report.CheckedOnline
                    ? "Every installed Workshop item is current."
                    : "Every recorded Workshop item is current; pass --online to check every installed item."));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld Workshop status", fields),
            view);
    }

    private ProductCommandResult VerifyWorkshop()
    {
        RimWorldWorkshopIntegrityView view;
        try
        {
            view = workspace.VerifyWorkshop();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }

        var fields = new List<ResultField>
        {
            new("Items", view.Items.Count.ToString(CultureInfo.InvariantCulture)),
            new("Complete", view.Complete.ToString(CultureInfo.InvariantCulture)),
            new("Incomplete", view.Incomplete.ToString(CultureInfo.InvariantCulture)),
            new("Missing", view.Missing.ToString(CultureInfo.InvariantCulture)),
            new("Extra", view.Extra.ToString(CultureInfo.InvariantCulture)),
            new("Unknown", view.Unknown.ToString(CultureInfo.InvariantCulture)),
        };
        if (view.Items.Count == 0)
        {
            fields.Add(new ResultField(
                "Summary", "Steam recorded no Workshop items for RimWorld."));
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("RimWorld Workshop integrity", fields),
                view);
        }

        var rows = view.Items
            .Select(item => new[]
            {
                ProductPresentation.Cell(
                    item.ItemId.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(item.State, IntegrityTone(item.State)),
                ProductPresentation.Cell(Size(item.ExpectedBytes)),
                ProductPresentation.Cell(Size(item.ActualBytes)),
                ProductPresentation.Cell(item.Path ?? item.Detail ?? "—", Emphasis.Muted),
            })
            .ToArray();
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "RimWorld Workshop integrity",
                ["Item", "State", "Expected", "Actual", "Path"],
                rows),
            view);
    }

    private static string Size(long? bytes) => bytes is { } value
        ? value.ToString("N0", CultureInfo.InvariantCulture) + " B"
        : "—";

    private static Emphasis IntegrityTone(string state) => state switch
    {
        SteamWorkshopIntegrityState.Complete => Emphasis.Positive,
        SteamWorkshopIntegrityState.Incomplete or SteamWorkshopIntegrityState.Missing =>
            Emphasis.Warning,
        SteamWorkshopIntegrityState.Extra => Emphasis.Negative,
        _ => Emphasis.Muted,
    };

    private ProductCommandResult Sort(RimWorldSortInput input)
    {
        var outcome = input.Apply ? workspace.ApplySort(input.Force) : workspace.SortPreview();
        var sort = outcome.Sort;
        var view = new RimWorldSortView(
            outcome.Applied,
            !outcome.Applied,
            sort.Order,
            sort.Diagnostics,
            sort.CycleMembers,
            sort.MissingDependencies,
            sort.IncompatiblePairs,
            sort.UnsupportedVersions,
            outcome.ModsConfigPath);
        if (sort.MissingActiveMods.Count > 0)
            view = view with { MissingActiveMods = sort.MissingActiveMods };
        if (sort.RulesApplied > 0)
            view = view with { RulesApplied = sort.RulesApplied };
        var fields = new List<ResultField>
        {
            new("Order", $"{sort.Order.Count.ToString(CultureInfo.InvariantCulture)} mods"),
            new("Applied", outcome.Applied ? "yes" : "no"),
            new("Rules", sort.RulesApplied.ToString(CultureInfo.InvariantCulture)),
            new("Config", DisplayText.Home(outcome.ModsConfigPath)),
        };
        if (sort.CycleMembers.Count > 0)
            fields.Add(new ResultField("Cycle", string.Join(", ", sort.CycleMembers)));
        if (sort.MissingDependencies.Count > 0)
            fields.Add(new ResultField("Missing", string.Join(", ", sort.MissingDependencies)));
        if (sort.MissingActiveMods.Count > 0)
            fields.Add(new ResultField(
                "Missing active", string.Join(", ", sort.MissingActiveMods)));
        if (sort.IncompatiblePairs.Count > 0)
            fields.Add(new ResultField("Incompatible", string.Join(", ", sort.IncompatiblePairs)));
        if (sort.UnsupportedVersions.Count > 0)
            fields.Add(new ResultField("Unsupported", string.Join(", ", sort.UnsupportedVersions)));
        fields.Add(new ResultField(
            "Next",
            outcome.Applied ? "rl rimworld play --allow-launch" : "rl rimworld mods sort --apply"));
        var rows = sort.Order
            .Select((packageId, index) => new[]
            {
                ProductPresentation.Cell(
                    (index + 1).ToString(CultureInfo.InvariantCulture)),
                ProductPresentation.Cell(packageId),
            })
            .ToArray();
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                outcome.Applied ? "Applied RimWorld load order" : "Proposed RimWorld load order",
                ["#", "Package ID"],
                rows),
            view);
    }

    private ProductCommandResult Validate()
    {
        var view = workspace.Validate();
        var fields = new List<ResultField>
        {
            new("Valid", view.Valid ? "yes" : "no"),
            new("Mods", view.ModCount.ToString(CultureInfo.InvariantCulture)),
            new("Active", view.ActiveCount.ToString(CultureInfo.InvariantCulture)),
            new("Duplicates", view.DuplicateCount.ToString(CultureInfo.InvariantCulture)),
            new("Missing", view.MissingDependencyCount.ToString(CultureInfo.InvariantCulture)),
            new("Cycles", view.CycleCount.ToString(CultureInfo.InvariantCulture)),
            new("Incompatible", view.IncompatibleCount.ToString(CultureInfo.InvariantCulture)),
            new("Unsupported", view.UnsupportedVersionCount.ToString(CultureInfo.InvariantCulture)),
            new("Rules", view.RulesApplied.ToString(CultureInfo.InvariantCulture)),
            new("Load folders", view.LoadFolderIssues.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var diagnostic in view.Diagnostics.Where(item => item.Severity != "info"))
            fields.Add(new ResultField(diagnostic.Code, diagnostic.Message));
        return new ProductCommandResult(true, fields, view);
    }

    private ProductCommandResult Dependencies(RimWorldModsDepsInput input)
    {
        var view = workspace.Dependencies(input.All);
        var fields = new List<ResultField>
        {
            new("Missing", view.Missing.Count.ToString(CultureInfo.InvariantCulture)),
            new("Inactive", view.Inactive.Count.ToString(CultureInfo.InvariantCulture)),
            new("Satisfied", view.Satisfied.Count.ToString(CultureInfo.InvariantCulture)),
            new("Downloadable", view.Downloadable.Count.ToString(CultureInfo.InvariantCulture)),
            new("Next", view.Next),
        };
        foreach (var entry in view.Missing)
        {
            fields.Add(new ResultField(
                entry.PackageId,
                (entry.DisplayName is null ? string.Empty : entry.DisplayName + "; ")
                + "required by " + string.Join(", ", entry.RequiredBy)
                + (entry.InstallCommand is null ? string.Empty : "; " + entry.InstallCommand)));
        }
        foreach (var diagnostic in view.Diagnostics.Where(item => item.Severity == "error"))
            fields.Add(new ResultField(diagnostic.Code, diagnostic.Message));
        var rows = view.Missing.Concat(view.Inactive)
            .Select(entry => new[]
            {
                ProductPresentation.Cell(
                    entry.Installed ? "inactive" : "missing",
                    entry.Installed ? Emphasis.Warning : Emphasis.Negative),
                ProductPresentation.Cell(entry.PackageId),
                ProductPresentation.Cell(entry.DisplayName ?? "—", Emphasis.Muted),
                ProductPresentation.Cell(string.Join(", ", entry.RequiredBy), Emphasis.Muted),
                ProductPresentation.Cell(entry.InstallCommand ?? "—", Emphasis.Muted),
            })
            .ToArray();
        var presentation = rows.Length == 0
            ? ProductPresentation.Panel("RimWorld dependencies", fields)
            : ProductPresentation.Table(
                "RimWorld dependencies",
                ["State", "Package", "Name", "Required by", "Install"],
                rows);
        return new RichProductResult(true, fields, presentation, view);
    }

    private ProductCommandResult RulesList(RimWorldRulesListInput input)
    {
        var view = workspace.RulesView(input.All);
        var fields = new List<ResultField>
        {
            new("Rules", view.Count.ToString(CultureInfo.InvariantCulture)),
            new("Installed", view.InstalledCount.ToString(CultureInfo.InvariantCulture)),
            new("Active", view.ActiveCount.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var source in view.Sources)
            fields.Add(new ResultField("Source", DisplayText.Home(source)));
        foreach (var warning in view.Warnings)
            fields.Add(new ResultField("Warning", warning));
        var rows = view.Rules
            .Select(rule => new[]
            {
                ProductPresentation.Cell(rule.PackageId),
                ProductPresentation.Cell(rule.LoadAfter.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(rule.LoadBefore.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(rule.IncompatibleWith.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                ProductPresentation.Cell(
                    rule.LoadBottom ? "bottom" : rule.LoadTop ? "top" : rule.IsFramework ? "framework" : "—",
                    rule.LoadBottom || rule.LoadTop ? Emphasis.Accent : Emphasis.Muted),
                ProductPresentation.Cell(rule.Comment ?? "—", Emphasis.Muted),
            })
            .ToArray();
        var presentation = rows.Length == 0
            ? ProductPresentation.Panel("RimWorld rules", fields)
            : ProductPresentation.Table(
                "RimWorld rules",
                ["Package", "After", "Before", "Incompatible", "Tier", "Comment"],
                rows);
        return new RichProductResult(true, fields, presentation, view);
    }

    private async Task<ProductCommandResult> ImportRulesAsync(
        RimWorldRulesImportInput input,
        CancellationToken ct)
    {
        var view = await workspace
            .ImportRulesAsync(input.Path, input.User, input.Overwrite, input.Yes, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Source", DisplayText.Home(view.Source)),
            new("Target", DisplayText.Home(view.Target)),
            new("Rules", view.Count.ToString(CultureInfo.InvariantCulture)),
            new("Replaced", view.Replaced ? "yes" : "no"),
            new("Next", "rl rimworld mods sort"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld rules imported", fields),
            view);
    }

    private async Task<ProductCommandResult> ImportAsync(
        RimWorldImportInput input,
        CancellationToken ct)
    {
        var result = await workspace
            .ImportModAsync(input.Path, input.Name, input.Yes, ct)
            .ConfigureAwait(false);
        var view = new RimWorldImportView(
            result.Source,
            result.TargetDir,
            result.PackageId,
            result.Name,
            result.Extracted);
        var fields = new List<ResultField>
        {
            new("Mod", result.Name),
            new("Package", result.PackageId),
            new("Target", DisplayText.Home(result.TargetDir)),
            new("Format", result.Extracted ? "zip" : "directory"),
            new("Next", "rl rimworld mods list --all"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("RimWorld mod imported", fields),
            view);
    }

    private ProductCommandResult Profiles()
    {
        var view = workspace.ListProfiles();
        var fields = view.Profiles
            .Select(profile => new ResultField(
                profile.Name,
                $"{profile.ModCount.ToString(CultureInfo.InvariantCulture)} mods; "
                + $"{profile.GameVersion ?? "unknown version"}; "
                + profile.SavedAt.ToString("u", CultureInfo.InvariantCulture)))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Profiles", "none"));
        fields.Add(new ResultField("Directory", DisplayText.Home(view.Directory)));
        return new ProductCommandResult(true, fields, view);
    }

    private ProductCommandResult SaveProfile(RimWorldProfileSaveInput input)
    {
        if (!RimWorldNames.IsSafeFileStem(input.Name))
            return ProductCommandResult.Failure(
                $"'{input.Name}' is not a safe profile name. Use one path segment without separators.");
        var view = workspace.SaveProfile(input.Name, input.Overwrite);
        return ProfileResult("Profile saved", view, "rl rimworld profiles list");
    }

    private ProductCommandResult ApplyProfile(RimWorldProfileApplyInput input)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure(
                "Applying a profile rewrites ModsConfig.xml. Re-run with --yes.");
        var view = workspace.ApplyProfile(input.Name);
        return ProfileResult("Profile applied", view, "rl rimworld play --allow-launch");
    }

    private ProductCommandResult DeleteProfile(RimWorldProfileDeleteInput input)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure(
                $"Deleting profile '{input.Name}' is destructive. Re-run with --yes.");
        var view = workspace.DeleteProfile(input.Name);
        return ProfileResult("Profile deleted", view, "rl rimworld profiles list");
    }

    private async Task<ProductCommandResult> ExportProfileAsync(
        RimWorldProfileExportInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure(
                "Exporting writes a profile file. Re-run with --yes.");
        var view = await workspace.ExportProfileAsync(input.Name, input.Path, ct)
            .ConfigureAwait(false);
        return ProfileResult("Profile exported", view, "rl rimworld profiles list");
    }

    private async Task<ProductCommandResult> ImportProfileAsync(
        RimWorldProfileImportInput input,
        CancellationToken ct)
    {
        var view = await workspace.ImportProfileAsync(input.Path, input.Name, input.Overwrite, ct)
            .ConfigureAwait(false);
        return ProfileResult("Profile imported", view, "rl rimworld profiles list");
    }

    private static ProductCommandResult ProfileResult(
        string title,
        RimWorldProfileView view,
        string next)
    {
        var fields = new List<ResultField>
        {
            new("Action", view.Action),
            new("Profile", view.Profile.Name),
            new("Mods", view.Profile.ActiveMods.Count.ToString(CultureInfo.InvariantCulture)),
            new("Path", DisplayText.Home(view.Path)),
            new("Next", next),
        };
        if (!string.IsNullOrWhiteSpace(view.Profile.GameVersion))
            fields.Add(new ResultField("Game version", view.Profile.GameVersion));
        if (view.MissingMods.Count > 0)
            fields.Add(new ResultField(
                "Missing",
                "Not installed: " + string.Join(", ", view.MissingMods)));
        if (view.Findings.Count > 0)
            fields.Add(new ResultField(
                "Findings",
                string.Join(", ", view.Findings
                    .Select(finding => finding.Code)
                    .Distinct(StringComparer.Ordinal))));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(title, fields),
            view);
    }

    private static ProductCommandResult ModsResult(RimWorldModsView view, string title)
    {
        var fields = view.Mods
            .Select(mod => new ResultField(
                mod.Active ? $"{mod.Name} (active)" : mod.Name,
                $"{mod.PackageId}; {SourceName(mod.Source)}; {mod.ModVersion ?? "no version"}"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Mods", view.Query is null ? "none" : "no matches"));
        foreach (var issue in view.Issues)
            fields.Add(new ResultField(issue.Code, issue.Message));
        fields.Add(new ResultField(
            "Next",
            "rl rimworld mods sort" + (view.IncludeInactive ? string.Empty : " --apply")));
        var presentation = view.Mods.Count == 0
            ? ProductPresentation.Panel(title, fields)
            : ProductPresentation.Table(
                title,
                [" ", "Mod", "Package", "Source", "Version"],
                view.Mods.Select(mod => new[]
                {
                    ProductPresentation.Cell(
                        mod.Active ? "\u25cf" : " ",
                        mod.Active ? Emphasis.Accent : Emphasis.Muted),
                    ProductPresentation.Cell(
                        mod.Name,
                        mod.Active ? Emphasis.Accent : Emphasis.Neutral),
                    ProductPresentation.Cell(mod.PackageId, Emphasis.Muted),
                    ProductPresentation.Cell(SourceName(mod.Source), Emphasis.Muted),
                    ProductPresentation.Cell(mod.ModVersion ?? "—", Emphasis.Muted),
                }));
        return new RichProductResult(true, fields, presentation, view);
    }

    private static string SourceName(RimWorldModSource source) => source switch
    {
        RimWorldModSource.Official => "official",
        RimWorldModSource.Workshop => "workshop",
        _ => "local",
    };

}
