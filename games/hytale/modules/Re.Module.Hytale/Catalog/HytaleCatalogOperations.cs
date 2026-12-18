using System.Globalization;
using Re.Abi;
using Re.Application;
using Re.Eco.Hytale;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Use cases behind the catalog commands. The flat fields are the plain-text truth; no
/// terminal code and no game-file write lives here.</summary>
internal sealed class HytaleCatalogOperations(
    HytaleGame game,
    HytaleCatalogClient catalog,
    IProgress<OperationProgress>? progress = null) : IHytaleCatalogOperations
{
    private readonly HytaleModsService _mods = new(game, catalog);
    private readonly HytaleMods _local = new(game);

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
                ("hytale.mods.search", HytaleModsSearchInput value) =>
                    await SearchAsync(value, ct),
                ("hytale.mods.info", HytaleModsInfoInput value) =>
                    await InfoAsync(value, ct),
                ("hytale.mods.files", HytaleModsFilesInput value) =>
                    await FilesAsync(value, ct),
                ("hytale.mods.plan", HytaleModsPlanInput value) =>
                    await PlanAsync(value, ct),
                ("hytale.mods.install", HytaleModsInstallInput value) =>
                    await InstallAsync(value, ct),
                ("hytale.mods.update", HytaleModsUpdateInput value) =>
                    await UpdateAsync(value, ct),
                ("hytale.mods.check", HytaleModsCheckInput value) =>
                    await CheckAsync(value, ct),
                ("hytale.mods.enable", HytaleModsToggleInput value) =>
                    await ToggleAsync(value, enabled: true, ct),
                ("hytale.mods.disable", HytaleModsToggleInput value) =>
                    await ToggleAsync(value, enabled: false, ct),
                ("hytale.mods.remove", HytaleModsRemoveInput value) =>
                    await RemoveAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale catalog operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> RemoveAsync(
        HytaleModsRemoveInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            throw new HytaleException("Removing a mod deletes a file; re-run with --yes.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var remaining = await _mods.RemoveManyAsync(instance.Id, input.Mods, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Removed", input.Mods),
            new("Remaining", remaining.Count.ToString(CultureInfo.InvariantCulture)),
            new("Next", "rl hytale mods list"),
        };
        var mods = await _local.ListAsync(instance.Id, ct).ConfigureAwait(false);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale mod removed", fields),
            new HytaleModList(instance.Id, mods));
    }

    private async Task<ProductCommandResult> SearchAsync(
        HytaleModsSearchInput input,
        CancellationToken ct)
    {
        if (!HytaleCatalogSources.TryNormalize(input.Source, out var source))
            throw new HytaleException("Use --source modifold or --source curseforge.");
        var search = await catalog.SearchAsync(
            new HytaleCatalogQuery(
                source,
                input.Query ?? string.Empty,
                Math.Max(1, input.Page),
                Math.Clamp(input.Limit, 1, 100)),
            ct).ConfigureAwait(false);
        var fields = search.Projects
            .Select(project => new ResultField(
                project.Title,
                $"{project.Key}; {project.Downloads.ToString(CultureInfo.InvariantCulture)} "
                + "downloads"))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Projects", "none"));
        fields.Add(new ResultField("Page", search.Page.ToString(CultureInfo.InvariantCulture)));
        fields.Add(new ResultField("More", search.HasMore ? "yes" : "no"));
        fields.Add(new ResultField("Next", "rl hytale mods info <project>"));
        return new ProductCommandResult(true, fields, search);
    }

    private async Task<ProductCommandResult> InfoAsync(
        HytaleModsInfoInput input,
        CancellationToken ct)
    {
        var (source, projectId) = Split(input.Project, input.Source);
        var project = await catalog.GetProjectAsync(source, projectId, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Project", project.Title),
            new("Id", project.Key),
            new("Slug", project.Slug),
            new("Summary", project.Summary),
            new("Downloads", project.Downloads.ToString(CultureInfo.InvariantCulture)),
            new("Updated", project.UpdatedAt?.ToString("u", CultureInfo.InvariantCulture) ?? "-"),
            new("Owner", project.Owner ?? "-"),
            new("Icon", project.IconUrl ?? "-"),
            new("Tags", project.Tags.Count == 0 ? "-" : string.Join(", ", project.Tags)),
            new("Game versions", project.GameVersions.Count == 0
                ? "-"
                : string.Join(", ", project.GameVersions)),
            new("Files", project.Files.Count.ToString(CultureInfo.InvariantCulture)),
            new("Next", $"rl hytale mods files {project.Key}"),
        };
        return new ProductCommandResult(true, fields, project);
    }

    private async Task<ProductCommandResult> FilesAsync(
        HytaleModsFilesInput input,
        CancellationToken ct)
    {
        var (source, projectId) = Split(input.Project, input.Source);
        var files = await catalog.GetFilesAsync(source, projectId, ct).ConfigureAwait(false);
        var fields = files
            .Select(file => new ResultField(
                file.Version,
                $"{file.Id}; {file.ReleaseChannel}; "
                + $"{file.SizeBytes.ToString(CultureInfo.InvariantCulture)} bytes; "
                + (file.DownloadUrl ?? "no download")))
            .ToList();
        if (fields.Count == 0)
            fields.Add(new ResultField("Files", "none"));
        fields.Add(new ResultField(
            "Next",
            $"rl hytale mods plan --select {source}:{projectId} --instance INSTANCE"));
        return new ProductCommandResult(
            true,
            fields,
            new HytaleCatalogFileList($"{source}:{projectId}", files));
    }

    private async Task<ProductCommandResult> PlanAsync(
        HytaleModsPlanInput input,
        CancellationToken ct)
    {
        var selections = ParseSelections(input.Select);
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var plan = await _mods.PlanAsync(instance.Id, selections, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Can apply", plan.CanApply ? "yes" : "no"),
            new("Files", plan.Packages.Count.ToString(CultureInfo.InvariantCulture)),
        };
        fields.AddRange(plan.Packages.Select(package => new ResultField(
            package.Project.Title,
            $"{package.File.Version}; {package.Project.Key}; file {package.File.Id}")));
        fields.AddRange(plan.Conflicts.Select(conflict => new ResultField(
            "Conflict",
            $"{conflict.Kind}; {conflict.Message}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField(
            "Next",
            plan.CanApply
                ? $"rl hytale mods install --select {input.Select} "
                    + "--allow-download --yes"
                : "Resolve the conflicts and plan again."));
        return new ProductCommandResult(true, fields, plan);
    }

    private async Task<ProductCommandResult> InstallAsync(
        HytaleModsInstallInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure("Installing mods needs --yes.");
        var selections = ParseSelections(input.Select);
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var result = await _mods.InstallAsync(
            instance.Id,
            selections,
            input.AllowDownload,
            ModProgress(),
            ct).ConfigureAwait(false);
        return Result(instance, result);
    }

    private async Task<ProductCommandResult> UpdateAsync(
        HytaleModsUpdateInput input,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure("Updating mods needs --yes.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var result = await _mods.UpdateAsync(
            instance.Id, input.AllowDownload, ModProgress(), ct).ConfigureAwait(false);
        return Result(instance, result);
    }

    private async Task<ProductCommandResult> ToggleAsync(
        HytaleModsToggleInput input,
        bool enabled,
        CancellationToken ct)
    {
        if (!input.Yes)
            return ProductCommandResult.Failure(
                $"{(enabled ? "Enabling" : "Disabling")} a mod needs --yes.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var mods = await _mods.SetEnabledManyAsync(instance.Id, input.Mods, enabled, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Changed", input.Mods),
            new(enabled ? "Enabled" : "Disabled", "yes"),
            new("Mods", mods.Count.ToString(CultureInfo.InvariantCulture)),
            new("Next", "rl hytale mods list"),
        };
        return new ProductCommandResult(
            true,
            fields,
            new HytaleModsToggleView(instance.Id, enabled, mods));
    }

    private async Task<ProductCommandResult> CheckAsync(
        HytaleModsCheckInput input,
        CancellationToken ct)
    {
        if (!input.AllowNetwork)
            return ProductCommandResult.Refusal(
                "hytale.network-consent",
                "Checking catalog updates needs --allow-network. Nothing is downloaded or written.");
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var plan = await _mods.PlanUpdateAsync(instance.Id, ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Updates", plan.Changes.Count.ToString(CultureInfo.InvariantCulture)),
            new("Selections", plan.Selections.Count.ToString(CultureInfo.InvariantCulture)),
        };
        fields.AddRange(plan.Changes.Select(change => new ResultField(
            change.Name,
            $"{change.FromFileId} -> {change.ToFileId}; {change.FileName}")));
        fields.AddRange(plan.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new ProductCommandResult(true, fields) { Payload = plan };
    }

    private static ProductCommandResult Result(
        HytaleInstance instance,
        HytaleModsResult result)
    {
        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
        };
        foreach (var change in result.Changes)
        {
            fields.Add(new ResultField(
                char.ToUpperInvariant(change.Action[0]) + change.Action[1..],
                $"{change.Name}; {change.PackageId}; {change.Version ?? "-"}"));
        }

        if (result.Changes.Count == 0)
            fields.Add(new ResultField("Changed", "none"));
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        fields.Add(new ResultField("Next", "rl hytale mods list"));
        return new ProductCommandResult(true, fields, result);
    }

    private IProgress<HytaleModProgress>? ModProgress() =>
        progress is null
            ? null
            : new Progress<HytaleModProgress>(value => progress.Report(new OperationProgress(
                "hytale.mods",
                OperationStatus.Running,
                value.Stage,
                value.Stage,
                value.TotalBytes > 0
                    ? Math.Clamp((double)value.CompletedBytes / value.TotalBytes, 0, 1)
                    : value.Total > 0
                        ? Math.Clamp((double)value.Completed / value.Total, 0, 1)
                        : 0,
                value.Completed,
                value.Total,
                value.CompletedBytes,
                value.TotalBytes,
                value.Item)));

    private static IReadOnlyList<HytaleModSelection> ParseSelections(string value)
    {
        var selections = new List<HytaleModSelection>();
        foreach (var part in value.Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!HytaleModSelection.TryParse(part, out var selection))
            {
                throw new HytaleException(
                    $"'{part}' is not a source:project or source:project@file selection.");
            }

            selections.Add(selection);
        }

        if (selections.Count == 0)
            throw new HytaleException("Add at least one --select source:project value.");
        return selections;
    }

    private static (string Source, string ProjectId) Split(string value, string? source)
    {
        var trimmed = value.Trim();
        var fallback = HytaleCatalogSources.TryNormalize(source, out var normalized)
            ? normalized
            : HytaleCatalogSources.Modifold;
        if (!HytaleModSelection.TryParse(trimmed, out var selection))
            throw new HytaleException($"'{value}' is not a catalog project.");
        return trimmed.Contains(':')
            ? (selection.Source, selection.ProjectId)
            : (fallback, selection.ProjectId);
    }
}
