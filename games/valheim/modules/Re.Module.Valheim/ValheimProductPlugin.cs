using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Application.Launching;
using Re.Eco.Valheim;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Valheim;

/// <summary>Registers the Valheim operations and command declarations. No terminal code lives
/// here: every use case returns the shared flat fields and a typed payload.</summary>
internal sealed class ValheimProductPlugin(
    ValheimGame game,
    BepInExLoader loader,
    ValheimMods mods,
    ValheimProfiles profiles,
    ValheimSteamHandoff handoff,
    IThunderstoreClient client,
    IProgress<OperationProgress>? operationProgress,
    ValheimPlugin? ecosystem = null,
    LaunchWorkflow? launchWorkflow = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.valheim");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IValheimOperations>(_ => new ValheimOperations(
            game, loader, mods, profiles, handoff, client, operationProgress,
            ecosystem, launchWorkflow));
        builder.AddValheimCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns local Valheim facts, Thunderstore requests and profile writes into the shared
/// product result shape.</summary>
internal sealed class ValheimOperations(
    ValheimGame game,
    BepInExLoader loader,
    ValheimMods mods,
    ValheimProfiles profiles,
    ValheimSteamHandoff handoff,
    IThunderstoreClient client,
    IProgress<OperationProgress>? operationProgress,
    ValheimPlugin? ecosystem = null,
    LaunchWorkflow? launchWorkflow = null) : IValheimOperations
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
                ("valheim.status", ValheimStatusInput) => await StatusAsync(ct),
                ("valheim.play", ValheimPlayInput value) => await PlayAsync(value, ct),
                ("valheim.loader.install", ValheimLoaderInstallInput value) =>
                    await InstallLoaderAsync(value, ct),
                ("valheim.loader.remove", ValheimLoaderRemoveInput value) =>
                    await RemoveLoaderAsync(value, ct),
                ("valheim.mods.search", ValheimModsSearchInput value) =>
                    await SearchAsync(value, ct),
                ("valheim.mods.install", ValheimModsInstallInput value) =>
                    await InstallModsAsync(value, ct),
                ("valheim.mods.list", ValheimModsListInput value) => ListMods(value),
                ("valheim.mods.enable", ValheimModsEnableInput value) =>
                    ToggleMods(value.Packages, true, value.Force),
                ("valheim.mods.disable", ValheimModsDisableInput value) =>
                    ToggleMods(value.Packages, false, value.Force),
                ("valheim.mods.remove", ValheimModsRemoveInput value) =>
                    RemoveMods(value),
                ("valheim.mods.outdated", ValheimModsOutdatedInput value) =>
                    await OutdatedAsync(value, ct),
                ("valheim.mods.update", ValheimModsUpdateInput value) =>
                    await UpdateAsync(value, ct),
                ("valheim.profiles.list", ValheimProfilesListInput) => ListProfiles(),
                ("valheim.profiles.create", ValheimProfilesCreateInput value) =>
                    CreateProfile(value),
                ("valheim.profiles.use", ValheimProfilesUseInput value) =>
                    UseProfile(value),
                ("valheim.profiles.delete", ValheimProfilesDeleteInput value) =>
                    DeleteProfile(value),
                ("valheim.profiles.export", ValheimProfilesExportInput value) =>
                    await ExportProfileAsync(value, ct),
                ("valheim.profiles.import", ValheimProfilesImportInput value) =>
                    ImportProfile(value),
                _ => ProductCommandResult.Failure(
                    $"Valheim operation '{operation}' is not available in this build."),
            };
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
        var active = status.ActiveProfile;
        var fields = new List<ResultField>
        {
            new("Steam", status.SteamFound ? status.SteamRoot ?? "found" : "not found"),
            new("Steam client", status.SteamClient.Detail),
            new("Valheim", app.Installed
                ? $"installed; {app.InstallDirectory}"
                : "not installed"),
            new("Valheim state", app.InstallState),
            new("Runtime", app.Installed ? app.Runtime : "—"),
            new("Executable", app.Executable ?? "—"),
            new("Loader", status.Loader.Installed
                ? $"installed{(status.Loader.Version is { } v ? " " + v : string.Empty)}"
                : "not installed"),
            new("Profile", active?.Name ?? "—"),
            new("Mods", status.EnabledMods.ToString(CultureInfo.InvariantCulture) + " enabled"),
            new("Running", status.Running ? "yes" : "no"),
            new("Pending updates", "unknown; run rl valheim mods outdated --allow-network"),
            new("Next", status.Next),
        };
        var (client, clientTone) = Client(status.SteamClient);
        var sections = new List<FetchSection>
        {
            new(
                "Steam",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Steam,
                        "Root",
                        HomePath(status.SteamRoot) ?? "not found",
                        status.SteamFound ? Emphasis.Neutral : Emphasis.Negative),
                    ProductPresentation.Fact(FetchIcon.State, "Client", client, clientTone),
                    ProductPresentation.Fact(
                        FetchIcon.Key,
                        "Account",
                        Account(status.SteamSession),
                        status.SteamSession.Known ? Emphasis.Neutral : Emphasis.Muted),
                ]),
            new(
                "Valheim",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Path,
                        "Game dir",
                        HomePath(app.InstallDirectory) ?? "not installed"),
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
                        "Target",
                        app.Installed ? app.Runtime : "—",
                        app.Installed ? Emphasis.Neutral : Emphasis.Muted),
                ]),
            new(
                "Mods",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Loader,
                        "Loader",
                        status.Loader.Installed
                            ? status.Loader.Version ?? "installed"
                            : "not installed",
                        status.Loader.Installed ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(
                        FetchIcon.Instance,
                        "Profile",
                        active is null
                            ? "—"
                            : $"{active.Name} · {active.Enabled}/{active.Packages} enabled",
                        active is null ? Emphasis.Muted : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Mods,
                        "Packages",
                        status.EnabledMods.ToString(CultureInfo.InvariantCulture) + " enabled"),
                    ProductPresentation.Fact(
                        FetchIcon.Clock,
                        "Updates",
                        "unknown; use mods outdated",
                        Emphasis.Muted),
                ]),
        };
        var persona = status.SteamSession.PersonaName is { Length: > 0 } name
            ? name
            : status.SteamSession.AccountName;
        return new FetchProductResult(
            true,
            fields,
            ProductPresentation.Fetch(
                persona is { Length: > 0 } ? $"{persona} @ Valheim" : "Valheim",
                new FetchEmblem("Valheim", "valheim"),
                sections,
                status.Next,
                ValheimLogo.Art),
            status);
    }

    private async Task<ProductCommandResult> PlayAsync(
        ValheimPlayInput input,
        CancellationToken ct)
    {
        var arguments = string.IsNullOrWhiteSpace(input.Args)
            ? []
            : input.Args.Split(
                ' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = input.ViaSteam
            ? await handoff.LaunchAsync(input.AllowLaunch, arguments, ct).ConfigureAwait(false)
            : await LaunchDirectThroughKernelAsync(input.AllowLaunch, arguments, ct)
                .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Mode", result.Mode),
            new("Action", result.Action),
            new("Command", result.Command ?? "—"),
        };
        if (result.ProcessId is { } process)
            fields.Add(new ResultField("Process", process));
        if (result.Warning is { } warning)
            fields.Add(new ResultField("Warning", warning));
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Next is { } next)
            fields.Add(new ResultField("Next", next));
        var view = new ValheimPlayView(
            result.Accepted,
            result.Preview,
            result.Mode,
            result.Action,
            result.Command,
            result.Error,
            result.Next,
            result.Warning,
            result.Loader);
        if (result.Preview)
        {
            fields.Add(new ResultField(
                "Consent", "Re-run with --allow-launch to start the game."));
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("Valheim launch preview", fields),
                view);
        }
        if (!result.Accepted)
        {
            return new RichProductResult(
                false,
                fields,
                ProductPresentation.Panel("Valheim launch refused", fields),
                view);
        }
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim Play", fields),
            view);
    }

    /// <summary>Starts the local game through the ecosystem's <see cref="ILaunchable"/> and the
    /// kernel supervisor, keeping the direct invocation's executable, argument order and Steam
    /// environment. Steam launch handoff is never routed here.</summary>
    private async Task<ValheimLaunchResult> LaunchDirectThroughKernelAsync(
        bool allowLaunch,
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        if (ecosystem is null)
        {
            return RefusedLaunch(
                "The Valheim ecosystem is not loaded, so nothing can be started.",
                status.Loader);
        }
        ecosystem.Launch.SetArguments(arguments);
        try
        {
            ValheimLocalLaunch local;
            try
            {
                local = await ecosystem.Launch.DescribeLocalAsync(ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException exception)
            {
                return RefusedLaunch(exception.Message, status.Loader);
            }
            var command = Display(local.Executable, local.Arguments);
            if (!allowLaunch)
            {
                return new ValheimLaunchResult(
                    false,
                    true,
                    local.Mode,
                    "preview",
                    command,
                    null,
                    "rl valheim play --allow-launch",
                    null,
                    local.Environment,
                    local.Warning,
                    local.Loader);
            }

            if (launchWorkflow is null)
            {
                return RefusedLaunch(
                    "The supervised launch workflow is not available in this composition, so "
                    + "nothing was started.",
                    local.Loader);
            }

            var subject = status.ActiveProfile?.Name ?? ValheimProfileNames.DefaultName;
            ApplicationLaunchResult launched;
            try
            {
                launched = await launchWorkflow!.LaunchAsync(
                    new ApplicationLaunchRequest(
                        new LaunchTarget(subject, ValheimPlugin.Kind),
                        AllowLaunch: true),
                    ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return RefusedLaunch(exception.Message, local.Loader);
            }
            if (launched.Refusal is { } refusal)
            {
                return RefusedLaunch(refusal.Message, local.Loader) with
                {
                    Next = refusal.Next ?? "rl valheim status",
                };
            }
            if (!launched.Approved)
                return RefusedLaunch("The launch was not approved.", local.Loader);
            var error = launched.Error
                ?? (launched.Started && !launched.Successful
                    ? "Valheim exited unsuccessfully."
                    : null);
            return new ValheimLaunchResult(
                launched.Started,
                false,
                local.Mode,
                launched.Started ? "managed-start" : "refused",
                command,
                error,
                "rl valheim status",
                null,
                local.Environment,
                local.Warning,
                local.Loader);
        }
        finally
        {
            ecosystem!.Launch.ClearArguments();
        }
    }

    private static ValheimLaunchResult RefusedLaunch(
        string error,
        ValheimLoaderState loader) =>
        new(
            false,
            false,
            "none",
            "refused",
            null,
            error,
            "rl valheim status",
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            null,
            loader);

    private static string Display(string program, IReadOnlyList<string> arguments) =>
        string.Join(' ', new[] { Quote(program) }.Concat(arguments.Select(Quote)));

    private static string Quote(string value) =>
        value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    private async Task<ProductCommandResult> InstallLoaderAsync(
        ValheimLoaderInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Failure(
                "Installing the loader downloads from Thunderstore and writes beside the game. "
                + "Re-run with --allow-network --allow-write: rl valheim loader install "
                + "--allow-network --allow-write");
        }
        profiles.EnsureDefaultActive();
        var state = loader.Inspect();
        var latest = await client.GetLatestAsync(
            ValheimSteam.LoaderNamespace, ValheimSteam.LoaderName, ct).ConfigureAwait(false);
        if (state.Installed && !input.Force
            && string.Equals(state.Version, latest.Version, StringComparison.Ordinal))
        {
            var already = new ValheimLoaderView(
                true,
                state.Detail,
                state.Version,
                0,
                0,
                [],
                [],
                true);
            var fields = new List<ResultField>
            {
                new("Loader", "already installed"),
                new("Version", latest.Version),
                new("Next", "rl valheim mods install <package> --allow-network --allow-write"),
            };
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("BepInEx loader is current", fields),
                already);
        }
        var zip = await client.DownloadAsync(latest, ct).ConfigureAwait(false);
        var result = await loader.InstallAsync(zip, latest.Version, input.Force, ct)
            .ConfigureAwait(false);
        return LoaderResult(result);
    }

    private async Task<ProductCommandResult> RemoveLoaderAsync(
        ValheimLoaderRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Removing the loader deletes files it owns. Re-run with --yes: "
                + "rl valheim loader remove --yes");
        }
        var result = await loader.RemoveAsync(ct).ConfigureAwait(false);
        var state = loader.Inspect();
        var fields = new List<ResultField>
        {
            new("Loader", "removed"),
            new("Deleted", result.Deleted.ToString(CultureInfo.InvariantCulture)),
        };
        if (result.Kept.Count > 0)
            fields.Add(new ResultField("Kept", string.Join(", ", result.Kept)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl valheim status"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("BepInEx loader removed", fields),
            new ValheimLoaderView(
                state.Installed,
                state.Detail,
                state.Version,
                0,
                result.Deleted,
                result.Kept,
                result.Warnings,
                false));
    }

    private static ProductCommandResult LoaderResult(ValheimLoaderResult result)
    {
        var fields = new List<ResultField>
        {
            new("Loader", result.AlreadyInstalled ? "already installed" : "installed"),
            new("Version", result.State.Version ?? "unknown"),
            new("Files", result.State.FileCount.ToString(CultureInfo.InvariantCulture)),
            new("Written", result.Written.ToString(CultureInfo.InvariantCulture)),
            new("Detail", result.State.Detail),
            new("Next", "rl valheim mods install <package> --allow-network --allow-write"),
        };
        if (result.Removed > 0)
            fields.Add(new ResultField(
                "Removed", result.Removed.ToString(CultureInfo.InvariantCulture)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("BepInEx loader ready", fields),
            new ValheimLoaderView(
                result.State.Installed,
                result.State.Detail,
                result.State.Version,
                result.Written,
                result.Removed,
                [],
                result.Warnings,
                result.AlreadyInstalled));
    }

    private async Task<ProductCommandResult> SearchAsync(
        ValheimModsSearchInput input,
        CancellationToken ct)
    {
        var page = await mods.SearchAsync(input.Query, input.Limit ?? 20, ct)
            .ConfigureAwait(false);
        var fields = page.Packages
            .Select(package => new ResultField(
                package.FullName,
                package.Description ?? $"{package.DownloadCount} downloads"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Results", "none"));
        fields.Add(new ResultField(
            "Next", "rl valheim mods install <package> --allow-network --allow-write"));
        var view = ProductPresentation.Table(
            "Thunderstore Valheim",
            ["Package", "Downloads", "Updated"],
            page.Packages.Select(package => new[]
            {
                ProductPresentation.Cell(package.FullName, Emphasis.Accent),
                ProductPresentation.Cell(
                    package.DownloadCount.ToString("N0", CultureInfo.InvariantCulture),
                    Emphasis.Muted),
                ProductPresentation.Cell(
                    package.LastUpdated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    ?? "—",
                    Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            view,
            new ValheimSearchView(page.Packages, page.TotalCount));
    }

    private async Task<ProductCommandResult> InstallModsAsync(
        ValheimModsInstallInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Failure(
                "Installing packages downloads from Thunderstore and writes into the active "
                + "profile. Re-run with --allow-network --allow-write: rl valheim mods install "
                + input.Packages + " --allow-network --allow-write");
        }
        var tokens = SplitPackages(input.Packages);
        if (tokens.Count == 0)
            return ProductCommandResult.Failure("Name at least one package.");
        operationProgress?.Report(new OperationProgress(
            "valheim.mods.install", OperationStatus.Running, "valheim.mods",
            "Resolving packages", 0, 0, 0, 0, 0));
        var result = await mods.InstallAsync(tokens, ct).ConfigureAwait(false);
        operationProgress?.Report(new OperationProgress(
            "valheim.mods.install", OperationStatus.Succeeded, "valheim.mods",
            "Packages installed", 1, 0, 0, 0, 0));
        var fields = new List<ResultField>
        {
            new("Requested", Join(result.Requested)),
            new("Installed", result.Installed.Count == 0
                ? "none"
                : string.Join(", ", result.Installed)),
        };
        if (result.Dependencies.Count > 0)
            fields.Add(new ResultField("Dependencies", Join(result.Dependencies)));
        fields.Add(new ResultField(
            "Loader",
            result.Loader is { } installed
                ? $"installed {installed.State.Version ?? "latest"}"
                : "already installed"));
        if (result.Loader is { } loaderResult)
        {
            fields.AddRange(loaderResult.Warnings.Select(warning =>
                new ResultField("Loader warning", warning)));
        }
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl valheim play --allow-launch"));
        var packages = mods.List(all: false);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim packages installed", fields),
            new ValheimModsView(packages) { Install = result });
    }

    private ProductCommandResult ListMods(ValheimModsListInput input)
    {
        var packages = mods.List(input.All);
        var fields = packages
            .Select(package => new ResultField(
                package.Enabled ? $"{package.Key} (enabled)" : package.Key,
                $"{package.Version}; {package.Files.Count} file(s)"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Packages", "none"));
        fields.Add(new ResultField("Next", "rl valheim play --allow-launch"));
        var view = ProductPresentation.Table(
            "Valheim packages",
            [" ", "Package", "Version", "Files"],
            packages.Select(package => new[]
            {
                ProductPresentation.Cell(
                    package.Enabled ? "\u25cf" : " ",
                    package.Enabled ? Emphasis.Accent : Emphasis.Muted),
                ProductPresentation.Cell(package.Key,
                    package.Enabled ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(package.Version, Emphasis.Muted),
                ProductPresentation.Cell(
                    package.Files.Count.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            view,
            new ValheimModsView(packages));
    }

    private ProductCommandResult ToggleMods(string packages, bool enabled, bool force)
    {
        var tokens = SplitPackages(packages);
        if (tokens.Count == 0)
            return ProductCommandResult.Failure("Name at least one package.");
        var result = mods.SetEnabled(tokens, enabled, force);
        var fields = new List<ResultField>
        {
            new("Enabled", enabled ? "yes" : "no"),
            new("Packages", string.Join(", ", result.Changed)),
        };
        if (result.DisabledDependents.Count > 0)
        {
            fields.Add(new ResultField(
                "Dependents disabled", string.Join(", ", result.DisabledDependents)));
        }
        fields.Add(new ResultField("Next", "rl valheim play --allow-launch"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel(
                enabled ? "Valheim packages enabled" : "Valheim packages disabled", fields),
            new ValheimModsView(mods.List(all: true)) { Toggle = result });
    }

    private ProductCommandResult RemoveMods(ValheimModsRemoveInput input)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Removing packages deletes files they own. Re-run with --yes: "
                + "rl valheim mods remove " + input.Packages + " --yes");
        }
        var tokens = SplitPackages(input.Packages);
        if (tokens.Count == 0)
            return ProductCommandResult.Failure("Name at least one package.");
        var result = mods.Remove(tokens, input.Force);
        var fields = new List<ResultField>
        {
            new("Removed", result.Removed.Count == 0
                ? "none"
                : string.Join(", ", result.Removed)),
        };
        if (result.DisabledDependents.Count > 0)
        {
            fields.Add(new ResultField(
                "Dependents disabled", string.Join(", ", result.DisabledDependents)));
        }
        if (result.Kept.Count > 0)
            fields.Add(new ResultField("Kept", string.Join(", ", result.Kept)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl valheim mods list --all"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim packages removed", fields),
            new ValheimModsView(mods.List(all: true)) { Remove = result });
    }

    private async Task<ProductCommandResult> OutdatedAsync(
        ValheimModsOutdatedInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork)
        {
            return ProductCommandResult.Failure(
                "Checking for updates reads Thunderstore. Re-run with --allow-network: "
                + "rl valheim mods outdated --allow-network");
        }
        var result = await mods.OutdatedAsync([], ct).ConfigureAwait(false);
        var fields = result.Packages
            .Select(package => new ResultField(
                package.Key, $"{package.InstalledVersion} -> {package.LatestVersion}"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Updates", "none"));
        fields.Add(new ResultField(
            "Next", "rl valheim mods update all --allow-network --allow-write"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Valheim updates",
                ["Package", "Installed", "Latest"],
                result.Packages.Select(package => new[]
                {
                    ProductPresentation.Cell(package.Key, Emphasis.Accent),
                    ProductPresentation.Cell(package.InstalledVersion, Emphasis.Muted),
                    ProductPresentation.Cell(package.LatestVersion, Emphasis.Positive),
                })),
            new ValheimUpdatesView(result.Packages));
    }

    private async Task<ProductCommandResult> UpdateAsync(
        ValheimModsUpdateInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork || !input.AllowWrite)
        {
            return ProductCommandResult.Failure(
                "Updating downloads from Thunderstore and writes into the active profile. "
                + "Re-run with --allow-network --allow-write: rl valheim mods update "
                + input.Packages + " --allow-network --allow-write");
        }
        var tokens = SplitPackages(input.Packages);
        var result = await mods.UpdateAsync(tokens, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Updated", result.Updated.Count == 0
                ? "none"
                : string.Join(", ", result.Updated.Select(package =>
                    $"{package.Key} {package.LatestVersion}"))),
        };
        if (result.Installed.Count > 0)
            fields.Add(new ResultField("Installed", string.Join(", ", result.Installed)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl valheim play --allow-launch"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim packages updated", fields),
            new ValheimUpdatesView(result.Updated) { Updated = result.Installed });
    }

    private ProductCommandResult ListProfiles()
    {
        var active = profiles.EnsureDefaultActive();
        var list = profiles.List();
        var fields = list
            .Select(profile => new ResultField(
                profile.Active ? $"{profile.Name} (active)" : profile.Name,
                $"{profile.Enabled}/{profile.Packages} enabled; {profile.Path}"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Profiles", "none"));
        fields.Add(new ResultField("Next", "rl valheim profiles use <name> --yes"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Table(
                "Valheim profiles",
                [" ", "Profile", "Enabled", "Packages"],
                list.Select(profile => new[]
                {
                    ProductPresentation.Cell(
                        profile.Active ? "\u25cf" : " ",
                        profile.Active ? Emphasis.Accent : Emphasis.Muted),
                    ProductPresentation.Cell(profile.Name,
                        profile.Active ? Emphasis.Accent : Emphasis.Neutral),
                    ProductPresentation.Cell(
                        profile.Enabled.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                    ProductPresentation.Cell(
                        profile.Packages.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                })),
            new ValheimProfilesView(list, active));
    }

    private ProductCommandResult CreateProfile(ValheimProfilesCreateInput input)
    {
        var profile = profiles.Create(input.Name);
        var fields = new List<ResultField>
        {
            new("Profile", profile.Name),
            new("Path", profile.Path),
            new("Next", $"rl valheim profiles use {profile.Name} --yes"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim profile created", fields),
            new ValheimProfileView(profile, null, [], []));
    }

    private ProductCommandResult UseProfile(ValheimProfilesUseInput input)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Activating a profile repoints the game's BepInEx links. Re-run with --yes: "
                + $"rl valheim profiles use {input.Name} --yes"
                + (input.Adopt ? " --adopt" : string.Empty));
        }
        profiles.EnsureDefaultActive();
        var result = profiles.Activate(input.Name, input.Adopt);
        var fields = new List<ResultField>
        {
            new("Profile", result.Profile.Name),
            new("Active", "yes"),
            new("Path", result.Profile.Path),
        };
        if (result.Previous is { } previous)
            fields.Add(new ResultField("Previous", previous));
        if (result.Adopted.Count > 0)
            fields.Add(new ResultField("Adopted", string.Join(", ", result.Adopted)));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl valheim play --allow-launch"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim profile active", fields),
            new ValheimProfileView(
                result.Profile, result.Previous, result.Adopted, result.Warnings));
    }

    private ProductCommandResult DeleteProfile(ValheimProfilesDeleteInput input)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Deleting a profile removes its directory. Re-run with --yes: "
                + $"rl valheim profiles delete {input.Name} --yes");
        }
        profiles.EnsureDefaultActive();
        var profile = profiles.List().FirstOrDefault(candidate => string.Equals(
            candidate.Name, input.Name, StringComparison.Ordinal))
            ?? new ValheimProfileSummary(input.Name, false, 0, 0, string.Empty);
        profiles.Delete(input.Name);
        var fields = new List<ResultField>
        {
            new("Deleted", input.Name),
            new("Next", "rl valheim profiles list"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim profile deleted", fields),
            new ValheimProfileView(profile, null, [], []));
    }

    private async Task<ProductCommandResult> ExportProfileAsync(
        ValheimProfilesExportInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
        {
            return ProductCommandResult.Failure(
                "Exporting writes a profile file. Re-run with --yes: rl valheim profiles export "
                + input.Name + " " + input.Path + " --yes");
        }
        profiles.EnsureDefaultActive();
        var document = await profiles.ExportAsync(input.Name, input.Path, ct)
            .ConfigureAwait(false);
        var profile = profiles.List().FirstOrDefault(candidate => string.Equals(
            candidate.Name, input.Name, StringComparison.Ordinal))
            ?? new ValheimProfileSummary(input.Name, false, 0, 0, string.Empty);
        var fields = new List<ResultField>
        {
            new("Profile", input.Name),
            new("File", Path.GetFullPath(input.Path)),
            new("Packages", document.Packages.Count.ToString(CultureInfo.InvariantCulture)),
            new("Next", "rl valheim profiles import <file>"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim profile exported", fields),
            new ValheimProfileView(profile, null, [], []));
    }

    private ProductCommandResult ImportProfile(ValheimProfilesImportInput input)
    {
        var profile = profiles.Import(input.Path, input.Name, input.Overwrite);
        var fields = new List<ResultField>
        {
            new("Profile", profile.Name),
            new("Packages", profile.Packages.ToString(CultureInfo.InvariantCulture)),
            new("Path", profile.Path),
            new("Next", $"rl valheim profiles use {profile.Name} --yes"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Valheim profile imported", fields),
            new ValheimProfileView(profile, null, [], []));
    }

    private static List<string> SplitPackages(string packages) =>
        packages.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

    private static string Join(IReadOnlyList<ValheimPackageRef> packages) =>
        packages.Count == 0 ? "none" : string.Join(", ", packages.Select(package => package.Display));

    private static (string Text, Emphasis Tone) Client(Re.Steam.SteamClientState client) =>
        client.Running
            ? (client.Pid is int pid ? $"running (pid {pid})" : "running", Emphasis.Positive)
            : client.Pid is int stale
                ? ($"stale (pid {stale})", Emphasis.Warning)
                : ("not running", Emphasis.Muted);

    private static string Account(Re.Steam.SteamSessionState session)
    {
        var name = session.PersonaName is { Length: > 0 } persona
            ? persona
            : session.AccountName;
        return session.Known && name is { Length: > 0 }
            ? name + " · ownership unverified"
            : "no remembered login";
    }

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
