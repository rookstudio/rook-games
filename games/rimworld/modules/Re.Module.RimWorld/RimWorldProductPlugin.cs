using System.Globalization;
using Re.Abi;
using Re.Application.Launching;
using Re.Eco.RimWorld;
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
    LaunchWorkflow? launchWorkflow = null) : IPlugin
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

        builder.Export<IRimWorldOperations>(_ => new RimWorldOperations(workspace, launch, launchWorkflow));
        builder.Export<IStorageBoundaryProvider>(_ => storage);
        builder.Export<IReconcilable>(_ => plan);
        builder.Export<ILaunchable>(_ => launch);
        builder.AddRimWorldCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns RimWorld workspace facts and actions into the shared product result shape.</summary>
internal sealed class RimWorldOperations(
    RimWorldWorkspace workspace,
    RimWorldLaunch launch,
    LaunchWorkflow? launchWorkflow = null) : IRimWorldOperations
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
                ("rimworld.mods.import", RimWorldImportInput value) => Import(value),
                ("rimworld.profiles.list", RimWorldProfilesListInput) => Profiles(),
                ("rimworld.profiles.save", RimWorldProfileSaveInput value) => SaveProfile(value),
                ("rimworld.profiles.apply", RimWorldProfileApplyInput value) => ApplyProfile(value),
                ("rimworld.profiles.delete", RimWorldProfileDeleteInput value) => DeleteProfile(value),
                ("rimworld.profiles.export", RimWorldProfileExportInput value) => ExportProfile(value),
                ("rimworld.profiles.import", RimWorldProfileImportInput value) => ImportProfile(value),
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
            new("Game", status.GameDir is null ? "not found" : HomePath(status.GameDir)),
            new("Config", HomePath(status.ConfigDir)),
            new("Version", status.Version ?? "unknown"),
            new("Install", status.InstallSource),
            new("Mods", $"{status.ModCount} installed, {status.ActiveCount} active"),
            new("Mods config", status.ModsConfigPresent ? "present" : "missing"),
            new("Load order", status.LoadOrderClean ? "clean" : "needs sort"),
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
                        status.GameDir is null ? "not found" : HomePath(status.GameDir),
                        status.Found ? Emphasis.Neutral : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Version, "Version", status.GameVersion ?? "unknown"),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "Install",
                        status.Found ? status.InstallSource : "not found",
                        status.Found ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Data, "Config", HomePath(status.ConfigDir)),
                ]),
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

    private ProductCommandResult Setup(RimWorldSetupInput input)
    {
        var view = workspace.Setup(input.GameDir, input.ConfigDir, input.Clear);
        var fields = new List<ResultField>
        {
            new("Game", view.GameDir is null ? "not set" : HomePath(view.GameDir)),
            new("Config", view.ConfigDir is null ? "not set" : HomePath(view.ConfigDir)),
            new("Cleared", view.Cleared ? "yes" : "no"),
            new("Settings", HomePath(view.SettingsFile)),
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
        var install = workspace.ResolveInstall();
        var arguments = RimWorldLaunch.ParseArguments(input.Args);
        var gameDir = install.GameDir;
        var executable = gameDir is null
            ? null
            : RimWorldLaunch.FindExecutable(
                gameDir, RuntimePlatformExtensions.From(workspace.Platform));

        // Steam owns only the case where the install came from it and no native executable exists.
        // That handoff is external; every native start goes through the shared workflow below.
        if (executable is null && install.FromSteam)
        {
            var steam = await workspace
                .LaunchViaSteamAsync(input.AllowLaunch, arguments, ct)
                .ConfigureAwait(false);
            return PlayResult(steam);
        }

        launch.SetArguments(arguments);
        try
        {
            if (launchWorkflow is null)
                return await UnsupervisedPlayAsync(input.AllowLaunch, ct).ConfigureAwait(false);

            ApplicationLaunchResult launched;
            try
            {
                launched = await launchWorkflow.LaunchAsync(
                    new ApplicationLaunchRequest(
                        new LaunchTarget(RimWorldSubject.InstallId, RimWorldSubject.Kind),
                        AllowLaunch: input.AllowLaunch),
                    ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return PlayFailure("rimworld.launch-failed", exception.Message);
            }

            return PlayResult(launched);
        }
        finally
        {
            launch.ClearArguments();
        }
    }

    /// <summary>Previews the exact native invocation when no shared launch workflow is composed,
    /// but never starts a process: the old direct start is gone, so an approved launch is refused
    /// rather than bypassing the kernel.</summary>
    private async Task<ProductCommandResult> UnsupervisedPlayAsync(
        bool allowLaunch,
        CancellationToken ct)
    {
        LaunchDescription description;
        try
        {
            description = await launch.DescribeAsync(
                new EntityRef(RimWorldSubject.Kind, RimWorldSubject.InstallId),
                new LaunchRequest(Identity: null),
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
            Error: null));
    }

    private static ProductCommandResult PlayResult(ApplicationLaunchResult launched)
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
        var rendered = PlayResult(result);
        if (error is null)
            return rendered;
        return rendered with
        {
            Error = launched.Refusal is { } refusal
                ? new ProductError(refusal.Code, refusal.Message, refusal.Next)
                : new ProductError("rimworld.launch-failed", error),
        };
    }

    private static ProductCommandResult PlayResult(RimWorldPlayResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var view = new RimWorldPlayView(
            result.Action,
            result.Preview,
            result.Launched,
            result.Program,
            result.Arguments,
            result.SteamFallback,
            result.Error);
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
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(
                enabled ? "RimWorld mods enabled" : "RimWorld mods disabled",
                fields),
            view);
    }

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
        var fields = new List<ResultField>
        {
            new("Order", $"{sort.Order.Count.ToString(CultureInfo.InvariantCulture)} mods"),
            new("Applied", outcome.Applied ? "yes" : "no"),
            new("Config", HomePath(outcome.ModsConfigPath)),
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
        };
        foreach (var diagnostic in view.Diagnostics.Where(item => item.Severity != "info"))
            fields.Add(new ResultField(diagnostic.Code, diagnostic.Message));
        return new ProductCommandResult(true, fields, view);
    }

    private ProductCommandResult Import(RimWorldImportInput input)
    {
        var result = workspace.ImportMod(input.Path, input.Name, input.Yes);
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
            new("Target", HomePath(result.TargetDir)),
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
        fields.Add(new ResultField("Directory", HomePath(view.Directory)));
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

    private ProductCommandResult ExportProfile(RimWorldProfileExportInput input)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure(
                "Exporting writes a profile file. Re-run with --yes.");
        var view = workspace.ExportProfile(input.Name, input.Path);
        return ProfileResult("Profile exported", view, "rl rimworld profiles list");
    }

    private ProductCommandResult ImportProfile(RimWorldProfileImportInput input)
    {
        var view = workspace.ImportProfile(input.Path, input.Name, input.Overwrite);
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
            new("Path", HomePath(view.Path)),
            new("Next", next),
        };
        if (!string.IsNullOrWhiteSpace(view.Profile.GameVersion))
            fields.Add(new ResultField("Game version", view.Profile.GameVersion));
        if (view.MissingMods.Count > 0)
            fields.Add(new ResultField(
                "Missing",
                "Not installed: " + string.Join(", ", view.MissingMods)));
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

    private static string? HomePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            return path;
        home = Path.TrimEndingDirectorySeparator(home);
        if (path.Equals(home, StringComparison.Ordinal))
            return "~";
        var prefix = home + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal)
            ? "~" + path[home.Length..]
            : path;
    }
}
