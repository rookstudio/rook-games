using System.Globalization;
using Re.GameKit;
using Re.Abi;
using Re.Application;
using Re.Eco.Terraria;
using Re.Module.Sdk;
using Re.Product;
using Re.Steam;
using Re.Vocab.Core;

namespace Re.Module.Terraria;

/// <summary>Registers the Terraria operations and the declarations the GUI reads. The plugin has
/// no terminal code: every use case returns the same flat fields and typed payload contract the
/// other product modules use.</summary>
internal sealed class TerrariaProductPlugin(
    TerrariaGame game,
    TerrariaMods mods,
    TerrariaModCatalog catalog,
    IProgress<OperationProgress>? operationProgress,
    IExternalPlaySessions? externalPlays = null,
    IGameLaunchGate? launchGate = null,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.terraria");

    public void Configure(IPluginBuilder builder)
    {
        var runner = new TerrariaTargetLaunch(game, launchGate);
        builder.Contribute(VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(TerrariaTargetLaunch.Kind, [Aspects.Launchable], "Terraria via Steam"));
        builder.Export<ILaunchable>(_ => runner);
        builder.Export<IStorageBoundaryProvider>(_ => runner);
        builder.Export<ITerrariaOperations>(_ => new TerrariaOperations(
            game, mods, catalog, operationProgress, externalPlays, launchGate,
            selectedFiles, stagingRoot));
        builder.AddCommandsFromAssembly(
            typeof(TerrariaProductPlugin).Assembly, typeof(ITerrariaOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns local Steam facts and Steam requests into the shared product result shape.</summary>
internal sealed class TerrariaOperations(
    TerrariaGame game,
    TerrariaMods mods,
    TerrariaModCatalog catalog,
    IProgress<OperationProgress>? operationProgress,
    IExternalPlaySessions? externalPlays = null,
    IGameLaunchGate? launchGate = null,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null) : ITerrariaOperations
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
                ("terraria.status", TerrariaStatusInput) => await StatusAsync(ct),
                ("terraria.install", TerrariaInstallInput value) => await InstallAsync(value, ct),
                ("terraria.play", TerrariaPlayInput value) => await PlayAsync(value, ct),
                ("terraria.mods.list", TerrariaModsListInput) => await ModsAsync(ct),
                ("terraria.mods.search", TerrariaModsSearchInput value) => await SearchAsync(value, ct),
                ("terraria.mods.install", TerrariaModsInstallInput value) =>
                    await InstallModsAsync(value, ct),
                ("terraria.mods.update", TerrariaModsUpdateInput value) =>
                    await UpdateModsAsync(value, ct),
                ("terraria.worlds.list", TerrariaWorldsInput) =>
                    await LocalListAsync("world", TerrariaLocalData.Worlds(game.Layout)),
                ("terraria.players.list", TerrariaPlayersInput) =>
                    await LocalListAsync("player", TerrariaLocalData.Players(game.Layout)),
                ("terraria.worlds.rename", TerrariaWorldRenameInput value) =>
                    RenameLocal("world", value.Name, value.To),
                ("terraria.worlds.delete", TerrariaWorldDeleteInput value) =>
                    DeleteLocal("world", value.Name, value.Yes),
                ("terraria.players.rename", TerrariaPlayerRenameInput value) =>
                    RenameLocal("player", value.Name, value.To),
                ("terraria.players.delete", TerrariaPlayerDeleteInput value) =>
                    DeleteLocal("player", value.Name, value.Yes),
                ("terraria.server.config", TerrariaServerConfigInput) => ServerConfig(),
                ("terraria.server.command", TerrariaServerCommandInput) => ServerCommand(),
                ("terraria.logs", TerrariaLogsInput value) =>
                    await LogsAsync(value, ct),
                ("terraria.mods.export", TerrariaModsExportInput value) =>
                    await ExportModsAsync(value, ct),
                ("terraria.mods.import", TerrariaModsImportInput value) =>
                    await ImportModsAsync(value, ct),
                ("terraria.mods.enable", TerrariaModsEnableInput value) =>
                    await ToggleAsync(value.Mod, true, ct),
                ("terraria.mods.disable", TerrariaModsDisableInput value) =>
                    await ToggleAsync(value.Mod, false, ct),
                _ => ProductCommandResult.Failure(
                    $"Terraria operation '{operation}' is not available in this build."),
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
        var enabled = status.Mods.Count(mod => mod.Enabled);
        var fields = new List<ResultField>
        {
            new("Steam", status.SteamFound ? status.SteamRoot ?? "found" : "not found"),
            new("Steam discovery", status.Discovery?.Detail ?? "not inspected"),
            new("Steam client", status.SteamClient.Detail),
            new("Steam session", status.SteamSession.Detail),
            new("Ownership", status.SteamOwnership.Detail),
            new("Steam required", "yes"),
            new("Terraria", App(status.Vanilla)),
            new("Terraria state", status.Vanilla.InstallState),
            new("tModLoader", App(status.TModLoader)),
            new("tModLoader state", status.TModLoader.InstallState),
            new("tModLoader bootstrap", status.Bootstrap.Detail),
            new("Target", $"{status.Target.Runtime} ({status.Target.SteamIntegration})"),
            new("Target supported", status.Target.Supported ? "yes" : "no"),
            new("Workshop hint", status.Target.WorkshopHint),
            new("Mods", $"{status.Mods.Count} installed, {enabled} enabled"),
            new("DLC apps", DlcText(status)),
            new("tModLoader save", status.Layout.TModLoaderRoot),
            new("Next", status.Next),
        };
        var (client, clientTone) = Client(status.SteamClient);
        var (account, accountTone) = Account(status.SteamSession);
        var (bootstrap, bootstrapTone) = BootstrapState(status.Bootstrap);
        var (workshop, workshopTone) = WorkshopState(status);
        var gamesTone = status.Vanilla.Installed && status.TModLoader.Installed
            ? Emphasis.Neutral
            : status.ReadyToPlay ? Emphasis.Warning : Emphasis.Muted;
        var sections = new List<FetchSection>
        {
            new(
                "Steam",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Store,
                        "Root",
                        SteamRoot(status),
                        status.SteamFound ? Emphasis.Neutral : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.State, "Client", client, clientTone),
                    ProductPresentation.Fact(
                        FetchIcon.Key, "Account", account, accountTone),
                ]),
            new(
                "Terraria",
                [
                    ProductPresentation.Fact(
                        FetchIcon.Path, "Game dir", GameDir(status)),
                    ProductPresentation.Fact(
                        FetchIcon.Package, "Game", GameBuilds(status), gamesTone),
                    ProductPresentation.Fact(
                        FetchIcon.Info, "Bootstrap", bootstrap, bootstrapTone),
                    ProductPresentation.Fact(
                        FetchIcon.Mods,
                        "Mods",
                        $"{status.Mods.Count} installed · {enabled} enabled"),
                    ProductPresentation.Fact(
                        FetchIcon.Package,
                        "DLC apps",
                        DlcText(status),
                        status.Vanilla.DlcAppIds.Count + status.TModLoader.DlcAppIds.Count == 0
                            ? Emphasis.Muted
                            : Emphasis.Neutral),
                    ProductPresentation.Fact(
                        FetchIcon.Data, "Save", DisplayText.Home(status.Layout.TModLoaderRoot)),
                    ProductPresentation.Fact(
                        FetchIcon.Target,
                        "Target",
                        Target(status.Target),
                        status.Target.Supported ? Emphasis.Positive : Emphasis.Negative),
                    ProductPresentation.Fact(
                        FetchIcon.Warning, "Workshop", workshop, workshopTone),
                ]),
        };
        var persona = status.SteamSession.PersonaName is { Length: > 0 } name
            ? name
            : status.SteamSession.AccountName;
        return new FetchProductResult(
            true,
            fields,
            ProductPresentation.Fetch(
                persona is { Length: > 0 } ? $"{persona} @ Terraria" : "Terraria",
                new FetchEmblem("Terraria", "terraria"),
                sections,
                status.Next,
                TerrariaLogo.Art),
            status);
    }

    private async Task<ProductCommandResult> InstallAsync(
        TerrariaInstallInput input,
        CancellationToken ct)
    {
        var edition = input.Edition ?? TerrariaEdition.TModLoader;
        var result = await game.InstallAsync(edition, input.AllowLaunch, ct)
            .ConfigureAwait(false);
        var fields = ResultFields(result);
        if (result.Preview)
        {
            fields.Add(new ResultField(
                "Consent", "Re-run with --allow-launch to open Steam's install flow."));
            fields.Add(new ResultField("Next", TerrariaGame.InstallCommand(edition)));
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("Terraria install preview", fields),
                result);
        }
        if (!result.Accepted)
        {
            fields.Add(new ResultField(
                "Next", result.InstallCommand ?? TerrariaGame.InstallCommand(edition)));
            return new RichProductResult(
                false,
                fields,
                ProductPresentation.Panel("Terraria install refused", fields),
                result)
            {
                Error = new ProductError(
                    "terraria.install-refused",
                    result.Error ?? "Steam refused the install request.",
                    result.InstallCommand ?? TerrariaGame.InstallCommand(edition)),
            };
        }
        fields.Add(new ResultField("Download", "Steam owns the download and its queue."));
        fields.Add(new ResultField("Next", "rl terraria status"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Steam install requested", fields),
            result);
    }

    private async Task<ProductCommandResult> PlayAsync(
        TerrariaPlayInput input,
        CancellationToken ct)
    {
        var status = await game.StatusAsync(ct).ConfigureAwait(false);
        var edition = input.Edition ?? status.PreferredEdition;
        var warnings = new List<string>();
        if (launchGate is not null && input.AllowLaunch)
        {
            var gate = await TerrariaLaunchGate
                .PrepareAsync(launchGate, "rl terraria status", ct)
                .ConfigureAwait(false);
            if (gate.Decision is not null)
                warnings.AddRange(gate.Decision.Warnings);
            if (gate.Failure is { } failure)
            {
                if (failure.Code == TerrariaLaunchGate.FailedCode)
                    return ProductCommandResult.Failed(failure);
                var blocked = TerrariaActionResult.Refuse(
                    edition, "play", failure.Message, failure.Next) with
                {
                    Warnings = warnings.ToArray(),
                };
                var blockedFields = ResultFields(blocked);
                blockedFields.Add(new ResultField("Error code", failure.Code));
                blockedFields.AddRange(warnings.Select(
                    warning => new ResultField("Warning", warning)));
                blockedFields.Add(new ResultField("Next", failure.Next!));
                return new RichProductResult(
                    false,
                    blockedFields,
                    ProductPresentation.Panel("Terraria launch refused", blockedFields),
                    blocked)
                {
                    Error = failure,
                };
            }
        }
        var result = await game.LaunchAsync(edition, input.AllowLaunch, null, ct)
            .ConfigureAwait(false);
        if (warnings.Count > 0)
            result = result with { Warnings = warnings.ToArray() };
        var fields = ResultFields(result);
        fields.AddRange(warnings.Select(warning => new ResultField("Warning", warning)));
        if (result.Preview)
        {
            fields.Add(new ResultField(
                "Consent", "Re-run with --allow-launch to ask Steam to start the game."));
            fields.Add(new ResultField("Next", TerrariaGame.PlayCommand(edition)));
            return new RichProductResult(
                true,
                fields,
                ProductPresentation.Panel("Terraria launch preview", fields),
                result);
        }
        if (!result.Accepted)
        {
            if (result.InstallCommand is not null)
                fields.Add(new ResultField("Next", result.InstallCommand));
            return new RichProductResult(
                false,
                fields,
                ProductPresentation.Panel("Terraria launch refused", fields),
                result)
            {
                Error = new ProductError(
                    "terraria.launch-refused",
                    result.Error ?? "Steam did not accept the launch request.",
                    result.InstallCommand),
            };
        }
        var sessionWarning = await TerrariaExternalPlays.RecordAsync(
            game, externalPlays, edition, result, ct).ConfigureAwait(false);
        if (sessionWarning is not null)
            fields.Add(new ResultField("Play session", sessionWarning));
        fields.Add(new ResultField("Process", "Steam owns the game process and its exit."));
        fields.Add(new ResultField(
            "Caveat", "Steam applies updates and this command returns when Steam accepts the "
            + "launch, not when a world loads."));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Terraria Play", fields),
            result);
    }

    private async Task<ProductCommandResult> ModsAsync(CancellationToken ct)
    {
        var listing = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var list = listing.Mods;
        if (list.Count == 0)
        {
            var emptyFields = new List<ResultField> { new("Mods", "none") };
            emptyFields.AddRange(
                listing.Issues.Select(issue => new ResultField("Skipped", issue.File + ": " + issue.Reason)));
            return new ProductCommandResult(
                true,
                emptyFields,
                new TerrariaModsView(list) { Issues = listing.Issues });
        }
        var fields = list
            .Select(mod => new ResultField(
                mod.Enabled ? $"{mod.Name} (enabled)" : mod.Name,
                $"{mod.DisplayName}; {mod.Version}; {mod.Source}"))
            .ToList();
        fields.AddRange(
            listing.Issues.Select(issue => new ResultField("Skipped", issue.File + ": " + issue.Reason)));
        var view = ProductPresentation.Table(
            "tModLoader mods",
            [" ", "Mod", "Version", "Source"],
            list.Select(mod => new[]
            {
                ProductPresentation.Cell(
                    mod.Enabled ? "\u25cf" : " ",
                    mod.Enabled ? Emphasis.Accent : Emphasis.Muted),
                ProductPresentation.Cell(mod.Name,
                    mod.Enabled ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(mod.Version, Emphasis.Muted),
                ProductPresentation.Cell(mod.Source, Emphasis.Muted),
            }));
        return new RichProductResult(
            true,
            fields,
            view,
            new TerrariaModsView(list) { Issues = listing.Issues });
    }

    private static Task<ProductCommandResult> LocalListAsync(
        string kind,
        IReadOnlyList<TerrariaLocalFile> files)
    {
        var fields = files
            .Select(file => new ResultField(
                file.Name,
                $"{file.Bytes.ToString(CultureInfo.InvariantCulture)} bytes; "
                + file.ModifiedUtc.ToString("u", CultureInfo.InvariantCulture)))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Files", "none"));
        return Task.FromResult<ProductCommandResult>(
            new ProductCommandResult(
                true,
                fields,
                new TerrariaLocalListView(kind, files)));
    }

    private ProductCommandResult RenameLocal(string kind, string name, string to)
    {
        var renamed = TerrariaLocalData.Rename(game.Layout, kind, name, to);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Kind", kind),
                new ResultField("From", name),
                new ResultField("To", renamed.Name),
                new ResultField("Path", renamed.Path),
            ],
            renamed);
    }

    private ProductCommandResult DeleteLocal(string kind, string name, bool confirmed)
    {
        if (!confirmed)
        {
            const string message = "Deleting local data requires --yes.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", "terraria.delete-consent"), new ResultField("Error", message)],
                new TerrariaLocalDeleteView(kind, name, Deleted: false))
            {
                Error = new ProductError("terraria.delete-consent", message),
            };
        }
        TerrariaLocalData.Delete(game.Layout, kind, name);
        return new ProductCommandResult(
            true,
            [new ResultField("Kind", kind), new ResultField("Deleted", name)],
            new TerrariaLocalDeleteView(kind, name, Deleted: true));
    }

    private ProductCommandResult ServerConfig()
    {
        var install = game.Environment?.FindApp(TerrariaSteam.TModLoaderAppId)?.InstallDirectory;
        var config = TerrariaServer.Read(game.Layout, install);
        var fields = new List<ResultField>
        {
            new("Config", config.File ?? "not found"),
            new("World", config.HasWorld ? config.Values["world"] : "not configured"),
        };
        fields.AddRange(config.Values
            .Where(pair => !string.Equals(pair.Key, "world", StringComparison.OrdinalIgnoreCase))
            .Select(pair => new ResultField(pair.Key, pair.Value)));
        fields.AddRange(config.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new ProductCommandResult(true, fields, config);
    }

    private ProductCommandResult ServerCommand()
    {
        var install = game.Environment?.FindApp(TerrariaSteam.TModLoaderAppId)?.InstallDirectory;
        var command = TerrariaServer.Command(install);
        if (command is null)
        {
            return ProductCommandResult.Failure(
                "tModLoader's server entrypoint was not found; Steam has not installed the app.");
        }
        return new ProductCommandResult(
            true,
            [
                new ResultField("Command", command),
                new ResultField("Working directory", install!),
                new ResultField("Started", "no (manual server start is intentionally not a launcher effect)"),
            ],
            new TerrariaServerCommandView(command, install!));
    }

    private async Task<ProductCommandResult> LogsAsync(
        TerrariaLogsInput input,
        CancellationToken ct)
    {
        var install = game.Environment?.FindApp(TerrariaSteam.TModLoaderAppId)?.InstallDirectory;
        var lines = await TerrariaLocalData.LogTailAsync(
            game.Layout, install, input.Lines ?? 200, ct).ConfigureAwait(false);
        var fields = lines
            .Select((line, index) => new ResultField(
                (index + 1).ToString(CultureInfo.InvariantCulture), line))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Logs", "none"));
        return new ProductCommandResult(true, fields, new TerrariaLogsView(lines));
    }

    private async Task<ProductCommandResult> ExportModsAsync(
        TerrariaModsExportInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
            return ProductCommandResult.Failure(
                "Exporting a modpack writes a file. Re-run with --allow-write.");
        var listing = await mods.ListWithIssuesAsync(ct).ConfigureAwait(false);
        var destination = Path.GetFullPath(input.File);
        TerrariaModpack pack;
        if (selectedFiles is null)
        {
            pack = await TerrariaLocalData.ExportAsync(
                game.Layout, listing.Mods, destination, ct).ConfigureAwait(false);
        }
        else
        {
            var directory = StagingDirectory();
            Directory.CreateDirectory(directory);
            var staged = Path.Combine(
                directory,
                "modpack-" + Guid.NewGuid().ToString("N") + ".tmodpack");
            try
            {
                pack = await TerrariaLocalData.ExportAsync(
                    game.Layout, listing.Mods, staged, ct).ConfigureAwait(false);
                await selectedFiles.ExportOutputAsync(
                    new SelectedFileExportRequest(staged, destination, Replace: true), ct)
                    .ConfigureAwait(false);
            }
            finally
            {
                TryDelete(staged);
            }
        }
        return new ProductCommandResult(
            true,
            [
                new ResultField("Modpack", destination),
                new ResultField("Mods", pack.Mods.Count.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Format", pack.Format),
            ],
            pack);
    }

    private async Task<ProductCommandResult> ImportModsAsync(
        TerrariaModsImportInput input,
        CancellationToken ct)
    {
        if (!input.AllowWrite)
            return ProductCommandResult.Failure(
                "Importing a modpack rewrites enabled.json. Re-run with --allow-write.");
        TerrariaModpackImport result;
        if (selectedFiles is null)
        {
            result = await TerrariaLocalData.ImportAsync(
                game.Layout, Path.GetFullPath(input.File), ct, mods).ConfigureAwait(false);
        }
        else
        {
            var directory = StagingDirectory();
            Directory.CreateDirectory(directory);
            var staged = await selectedFiles.StageInputAsync(
                new SelectedFileStageRequest(Path.GetFullPath(input.File), directory),
                ct).ConfigureAwait(false);
            try
            {
                result = await TerrariaLocalData.ImportAsync(
                    game.Layout, staged.Path, ct, mods).ConfigureAwait(false);
            }
            finally
            {
                TryDelete(staged.Path);
            }
        }
        var fields = new List<ResultField>
        {
            new("Enabled", result.Enabled.Count == 0
                ? "none"
                : string.Join(", ", result.Enabled)),
        };
        if (result.Missing.Count > 0)
            fields.Add(new ResultField(
                "Missing",
                "Not installed locally: " + string.Join(", ", result.Missing)));
        fields.Add(new ResultField("Next", "Start tModLoader to load the enabled set."));
        return new ProductCommandResult(true, fields, result);
    }

    private string StagingDirectory() =>
        string.IsNullOrWhiteSpace(stagingRoot)
            ? Path.Combine(game.Layout.DataRoot, "staging")
            : stagingRoot;

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private async Task<ProductCommandResult> UpdateModsAsync(
        TerrariaModsUpdateInput input,
        CancellationToken ct)
    {
        if (!input.AllowSources)
            throw new InvalidOperationException(
                "Refusing Workshop refresh without --allow-sources.");
        if (!input.AllowLaunch)
            throw new InvalidOperationException(
                "Refusing Workshop refresh without --allow-launch.");
        var progress = operationProgress is null
            ? null
            : new CallbackProgress<TerrariaProgress>(value =>
                operationProgress.Report(new OperationProgress(
                    "terraria.mods.update",
                    OperationStatus.Running,
                    "terraria.mods",
                    value.Stage,
                    value.Fraction,
                    0, 0, 0, 0)));
        var result = await mods.UpdateAsync(progress, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Updated", result.Requested.Count.ToString(CultureInfo.InvariantCulture)),
            new("Steam", string.IsNullOrWhiteSpace(result.Steam.Error)
                ? result.Steam.Output
                : result.Steam.Error),
            new("Next", "rl terraria mods list"),
        };
        return new ProductCommandResult(true, fields, result);
    }

    private async Task<ProductCommandResult> SearchAsync(
        TerrariaModsSearchInput input,
        CancellationToken ct)
    {
        var search = await catalog.SearchCompatibleAsync(
                input.Query,
                input.Limit ?? 20,
                game.InstalledTModLoaderVersion,
                ct)
            .ConfigureAwait(false);
        var results = search.Mods;
        if (results.Count == 0)
        {
            var emptyFields = new List<ResultField>
            {
                new("Results", "none"),
                new("Catalog", $"{search.Source} ({(search.Stale ? "stale" : "fresh")})"),
            };
            emptyFields.AddRange(
                search.Warnings.Select(warning => new ResultField("Warning", warning)));
            return new ProductCommandResult(
                true,
                emptyFields,
                new TerrariaModSearchView([])
                {
                    Source = search.Source,
                    FetchedAt = search.FetchedAt,
                    Stale = search.Stale,
                    InstalledTModLoaderVersion = search.InstalledTModLoaderVersion,
                    Warnings = search.Warnings,
                });
        }
        var fields = results
            .Select(mod => new ResultField(
                mod.DisplayName,
                $"{mod.InternalName}; workshop {mod.WorkshopId}; version {mod.Version}"))
            .ToList();
        var view = ProductPresentation.Table(
            "tModLoader Workshop",
            ["Mod", "Internal name", "Workshop id", "Version"],
            results.Select(mod => new[]
            {
                ProductPresentation.Cell(mod.DisplayName, Emphasis.Accent),
                ProductPresentation.Cell(mod.InternalName),
                ProductPresentation.Cell(
                    mod.WorkshopId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Emphasis.Muted),
                ProductPresentation.Cell(mod.Version, Emphasis.Muted),
            }));
        fields.Add(new ResultField(
            "Catalog",
            $"{search.Source} ({(search.Stale ? "stale" : "fresh")})"));
        fields.AddRange(search.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            view,
            new TerrariaModSearchView(results)
            {
                Source = search.Source,
                FetchedAt = search.FetchedAt,
                Stale = search.Stale,
                InstalledTModLoaderVersion = search.InstalledTModLoaderVersion,
                Warnings = search.Warnings,
            });
    }

    private async Task<ProductCommandResult> InstallModsAsync(
        TerrariaModsInstallInput input,
        CancellationToken ct)
    {
        var specs = input.Mods
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();
        if (specs.Length == 0)
            return ProductCommandResult.Failure("Name at least one Workshop id or mod name.");
        if (!input.AllowSources || !input.AllowLaunch)
        {
            var missing = !input.AllowSources ? "--allow-sources" : "--allow-launch";
            var message = "Installing mods downloads from Steam Workshop and starts the Steam "
                + $"client; pass both --allow-sources and --allow-launch (missing {missing}).";
            return ProductCommandResult.Failed(new ProductError(
                "terraria.mods.install-consent", message, "rl terraria mods install " + input.Mods));
        }

        var progress = operationProgress is null
            ? null
            : new CallbackProgress<TerrariaProgress>(value =>
                operationProgress.Report(new OperationProgress(
                    "terraria.mods.install",
                    OperationStatus.Running,
                    "terraria.mods",
                    value.Stage,
                    value.Fraction,
                    0, 0, 0, 0)));
        var result = await mods.InstallAsync(specs, input.Force, progress, ct)
            .ConfigureAwait(false);
        operationProgress?.Report(new OperationProgress(
            "terraria.mods.install",
            OperationStatus.Succeeded,
            "terraria.mods",
            "Mods enabled",
            1,
            0, 0, 0, 0));

        var fields = new List<ResultField>
        {
            new("Requested", string.Join(", ", result.Requested.Select(mod => mod.DisplayName))),
        };
        if (result.Dependencies.Count > 0)
            fields.Add(new ResultField(
                "Dependencies",
                string.Join(", ", result.Dependencies.Select(mod => mod.DisplayName))));
        fields.Add(new ResultField("Enabled", string.Join(", ", result.Enabled)));
        if (result.Warnings.Count > 0)
            fields.Add(new ResultField("Warnings", string.Join("; ", result.Warnings)));
        fields.Add(new ResultField("Next", "rl terraria mods list"));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("tModLoader mods installed", fields),
            result);
    }

    private async Task<ProductCommandResult> ToggleAsync(
        string name,
        bool enabled,
        CancellationToken ct)
    {
        var changed = await mods.SetEnabledAsync(name, enabled, ct).ConfigureAwait(false);
        if (!changed)
        {
            const string next = "rl terraria mods list";
            const string message = "No installed tModLoader mod matches the requested name.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", "terraria.mod.missing"), new ResultField("Error", message)],
                new TerrariaModToggle(name, enabled) { Next = next })
            {
                Error = new ProductError("terraria.mod.missing", message, next),
            };
        }
        var fields = new List<ResultField>
        {
            new("Mod", name),
            new("Enabled", enabled ? "yes" : "no"),
            new("Next", "Start tModLoader to load the new mod set: "
                + TerrariaGame.PlayCommand(TerrariaEdition.TModLoader)),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("tModLoader mod updated", fields),
            new TerrariaModToggle(name, enabled));
    }

    private static List<ResultField> ResultFields(TerrariaActionResult result)
    {
        var fields = new List<ResultField>
        {
            new("Edition", TerrariaSteam.DisplayName(result.Edition)),
            new("Action", result.Action),
        };
        if (result.LaunchOutcome is { } outcome)
            fields.Add(new ResultField("Launch outcome", OutcomeLabel(outcome)));
        if (result.Preview)
            fields.Add(new ResultField("Launch", "preview"));
        else if (result.Accepted && result.LaunchOutcome is null)
            fields.Add(new ResultField("Steam", "request accepted"));
        if (result.Error is not null)
            fields.Add(new ResultField("Error", result.Error));
        if (result.InstallCommand is not null)
            fields.Add(new ResultField("Install", result.InstallCommand));
        if (result.Steam is { } steam)
        {
            if (!string.IsNullOrWhiteSpace(steam.Error))
                fields.Add(new ResultField("Steam error", steam.Error));
            if (!string.IsNullOrWhiteSpace(steam.Output))
                fields.Add(new ResultField("Steam output", steam.Output.Trim()));
        }
        return fields;
    }

    private static string OutcomeLabel(string outcome) => outcome switch
    {
        TerrariaLaunchOutcome.ExternalHandoff =>
            "handed to Steam; Steam owns the game process and its exit",
        TerrariaLaunchOutcome.Refused => "refused; no game process was handed to Steam",
        TerrariaLaunchOutcome.ManagedExit => "managed exit",
        _ => outcome,
    };

    private static string SteamRoot(TerrariaStatus status)
    {
        if (!status.SteamFound)
            return "not found";
        var root = DisplayText.Home(status.SteamRoot) ?? "found";
        var extra = Math.Max(0, (status.Discovery?.Libraries.Count ?? 1) - 1);
        return extra == 0
            ? root
            : $"{root} (+{extra} librar{(extra == 1 ? "y" : "ies")})";
    }

    private static (string Text, Emphasis Tone) Client(SteamClientState client) =>
        client.Running
            ? (client.Pid is int running ? $"running (pid {running})" : "running",
                Emphasis.Positive)
            : client.Pid is int stale
                ? ($"stale (pid {stale})", Emphasis.Warning)
                : ("not running", Emphasis.Muted);

    private static (string Text, Emphasis Tone) Account(SteamSessionState session)
    {
        var name = session.PersonaName is { Length: > 0 } persona
            ? persona
            : session.AccountName;
        if (!session.Known)
            return ("no remembered login", Emphasis.Muted);
        return name is { Length: > 0 }
            ? ($"{name} · ownership unverified", Emphasis.Neutral)
            : ("remembered login · identity not read", Emphasis.Muted);
    }

    private static (string Text, Emphasis Tone) BootstrapState(TerrariaBootstrapState bootstrap) =>
        !bootstrap.Known
            ? ("—", Emphasis.Muted)
            : bootstrap.Pending
                ? ("pending first launch", Emphasis.Warning)
                : ("ready", Emphasis.Positive);

    private static (string Text, Emphasis Tone) WorkshopState(TerrariaStatus status) =>
        !status.TModLoader.Installed
            ? ("needs tModLoader", Emphasis.Muted)
            : status.Bootstrap.Pending
                ? ("after first launch", Emphasis.Warning)
                : status.WorkshopIssues.Count > 0
                    ? ($"{status.WorkshopIssues.Count} missing", Emphasis.Warning)
                    : ($"readable ({TerrariaSteam.TModLoaderAppId})", Emphasis.Positive);

    private static string DlcText(TerrariaStatus status)
    {
        var ids = status.Vanilla.DlcAppIds
            .Concat(status.TModLoader.DlcAppIds)
            .Distinct()
            .Order()
            .ToArray();
        return ids.Length == 0
            ? "none recorded"
            : string.Join(", ", ids.Select(id => id.ToString(CultureInfo.InvariantCulture)));
    }

    private static string GameDir(TerrariaStatus status)
    {
        var install = status.Vanilla.InstallDirectory ?? status.TModLoader.InstallDirectory;
        if (string.IsNullOrWhiteSpace(install))
            return "—";
        var directory = Path.GetDirectoryName(install);
        return DisplayText.Home(string.IsNullOrEmpty(directory) ? install : directory) ?? install;
    }

    private static string GameBuilds(TerrariaStatus status)
    {
        static string One(TerrariaApp app) => app.Installed
            ? string.IsNullOrWhiteSpace(app.BuildId)
                ? app.DisplayName
                : $"{app.DisplayName} {app.BuildId}"
            : $"{app.DisplayName} —";
        return $"{One(status.Vanilla)} · {One(status.TModLoader)}";
    }

    private static string Target(TerrariaTarget target)
    {
        var integration = target.SteamIntegration
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault();
        return string.IsNullOrWhiteSpace(integration)
            ? target.Runtime
            : $"{target.Runtime} · {integration}";
    }

    private static string App(TerrariaApp app) => app.Installed
        ? $"installed; {app.InstallDirectory}"
            + (string.IsNullOrWhiteSpace(app.BuildId) ? string.Empty : $"; build {app.BuildId}")
        : "not installed";

    private sealed class CallbackProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}


/// <summary>The one launch-gate composition Terraria uses for both direct Play and netplay joins:
/// the same ecosystem id and single-install instance id, one failure code, and a refused outcome
/// that preserves the gate's blocking reason and next command.</summary>
internal static class TerrariaLaunchGate
{
    internal const string FailedCode = "terraria.launch-gate-failed";
    internal const string BlockedCode = "terraria.launch-blocked";

    internal static async Task<(LaunchGateDecision? Decision, ProductError? Failure)> PrepareAsync(
        IGameLaunchGate gate,
        string fallbackNext,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(gate);
        LaunchGateDecision decision;
        try
        {
            decision = await gate
                .PrepareLaunchAsync(
                    TerrariaGameStatus.EcosystemId, ContentInstanceIds.Single, ct)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, new ProductError(FailedCode, exception.Message, Next: fallbackNext));
        }

        if (decision.Allowed)
            return (decision, null);

        var next = string.IsNullOrWhiteSpace(decision.Next) ? fallbackNext : decision.Next;
        var reason = string.IsNullOrWhiteSpace(decision.BlockingReason)
            ? "The platform launch gate blocked this launch."
            : decision.BlockingReason;
        return (decision, new ProductError(BlockedCode, reason, next));
    }
}

/// <summary>Starts the external play watch after Steam accepts a launch handoff. Steam owns the
/// process, so the watcher only observes the known edition process and never claims supervision.</summary>
internal static class TerrariaExternalPlays
{
    public static async Task<string?> RecordAsync(
        TerrariaGame game,
        IExternalPlaySessions? sessions,
        TerrariaEdition edition,
        TerrariaActionResult result,
        CancellationToken ct)
    {
        if (sessions is null
            || !result.Accepted
            || result.LaunchOutcome != TerrariaLaunchOutcome.ExternalHandoff)
        {
            return null;
        }

        var start = new PlaySessionStart(
            GameId: TerrariaGameStatus.EcosystemId,
            GameName: "Terraria",
            InstanceId: ContentInstanceIds.Single,
            InstanceName: TerrariaSteam.DisplayName(edition),
            Version: edition == TerrariaEdition.TModLoader
                ? game.InstalledTModLoaderVersion
                : null,
            Loader: edition == TerrariaEdition.TModLoader ? "tModLoader" : null,
            Source: PlaySessionSources.External,
            Tracking: PlayTrackingModes.External);
        var watch = new ExternalPlayWatch(start, TerrariaProcess.QueryFor(edition));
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
