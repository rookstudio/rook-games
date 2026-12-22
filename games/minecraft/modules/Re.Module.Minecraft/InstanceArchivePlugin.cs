using Re.Abi;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Eco.Minecraft.Instances;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Exports and imports complete Prism/MultiMC-compatible instance bundles.</summary>
internal interface IInstanceArchiveOperations : IProductOperations;

/// <summary>Exports one instance and its user data as a Prism/MultiMC zip.</summary>
[Payload(typeof(MinecraftInstanceArchiveExportView))]
[Command("re.product/minecraft.instance.export", Summary = "Export a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Description =
        "Export an instance as a Prism/MultiMC-compatible zip: mmc-pack.json, instance.cfg and the "
        + "game directory under .minecraft/. Launcher-managed trees (libraries, assets, versions, "
        + "runtime, natives, mod-generations, logs, crash-reports) are omitted unless --include names "
        + "them. An existing destination is refused unless --replace permits the overwrite.",
    Examples = new[]
    {
        "rl minecraft instance export MyPack MyPack.zip",
        "rl minecraft instance export MyPack MyPack.zip --format prism --replace",
    })]
internal sealed class InstanceExportCommand(IInstanceArchiveOperations service)
    : ProductCommand<IInstanceArchiveOperations, InstanceExportInput>(service, "instance.export");

/// <summary>Input for exporting an instance.</summary>
public sealed record InstanceExportInput(
    [property: Argument("instance", help: "The instance to export (name or id; Tab-completes)."),
        Completer(typeof(InstanceCompleter))]
    string Instance,
    [property: Argument("file", help: "Path to write the instance zip to.",
        Control = ParamControl.File, Effect = ParamEffect.Write)]
    string File,
    [property: Option("--format", help: "Archive format. Only prism (Prism/MultiMC) is supported.")]
    string Format = "prism",
    [property: Option("--include", help:
        "Comma-separated additional top-level entries to include even though they are normally "
        + "launcher-managed (for example logs or crash-reports).")]
    string? Include = null,
    [property: Flag("--replace", help: "Overwrite an existing file at the export path.",
        Effect = ParamEffect.Write)]
    bool Replace = false);

/// <summary>Imports a Prism/MultiMC instance zip.</summary>
[Payload(typeof(MinecraftInstanceArchiveImportView))]
[Command("re.product/minecraft.instance.import", Summary = "Import a Minecraft instance",
    Execution = CommandExecution.LongRunning,
    Description =
        "Import a Prism/MultiMC instance zip into a new instance, or merge it into an existing one "
        + "with --replace. Restores the game version, loader, launch settings and the game "
        + "directory. Launcher-managed trees and machine-specific Java paths are not imported.",
    Examples = new[]
    {
        "rl minecraft instance import MyPack.zip",
        "rl minecraft instance import MyPack.zip --name ImportedPack",
        "rl minecraft instance import MyPack.zip --name Existing --replace",
    })]
internal sealed class InstanceImportCommand(IInstanceArchiveOperations service)
    : ProductCommand<IInstanceArchiveOperations, InstanceImportInput>(service, "instance.import");

/// <summary>Input for importing an instance. An omitted name comes from instance.cfg, then
/// mmc-pack.json, then the archive file name. <c>--replace</c> merges into a matching instance
/// instead of refusing the collision.</summary>
public sealed record InstanceImportInput(
    [property: Argument("file", help: "Path to the Prism/MultiMC instance zip.",
        Control = ParamControl.File)]
    string File,
    [property: Option("--name", help:
        "Name for the imported instance; defaults to the name recorded in the archive.")]
    string? Name = null,
    [property: Flag("--replace", help:
        "Merge the archive into an existing instance instead of refusing the name collision.",
        Effect = ParamEffect.Write)]
    bool Replace = false);

/// <summary>The export result as a typed payload.</summary>
internal sealed record MinecraftInstanceArchiveExportView(
    string Instance,
    string File,
    string Format,
    string GameVersion,
    string? Loader,
    long Files,
    long Bytes,
    int SkippedLinks);

/// <summary>The import result as a typed payload.</summary>
internal sealed record MinecraftInstanceArchiveImportView(
    string Instance,
    string Name,
    string Source,
    string GameVersion,
    string? Loader,
    bool Merged,
    long Files,
    long Bytes,
    int SkippedLinks,
    IReadOnlyList<string> Warnings);

internal sealed class InstanceArchivePlugin(
    KernelWorkspace? workspace,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.instance-archive");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IInstanceArchiveOperations>(_ =>
            new InstanceArchiveAdapter(Store(), workspace, selectedFiles, scratchDirectory));
        builder.AddCommandsFromAssembly(
            typeof(InstanceArchivePlugin).Assembly, typeof(IInstanceArchiveOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft instance-archive store is not active.");
}

internal sealed class InstanceArchiveAdapter : IInstanceArchiveOperations
{
    private readonly MinecraftInstanceRegistry _instances;
    private readonly MinecraftInstanceArchive? _archive;
    private readonly ISelectedFileAccess? _selectedFiles;
    private readonly string _scratchDirectory;

    public InstanceArchiveAdapter(
        IStore store,
        KernelWorkspace? workspace,
        ISelectedFileAccess? selectedFiles = null,
        string? scratchDirectory = null)
    {
        _instances = new MinecraftInstanceRegistry(store);
        _archive = workspace is null
            ? null
            : new MinecraftInstanceArchive(_instances, workspace.World, store);
        _selectedFiles = selectedFiles;
        _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
            ? Path.Combine(workspace?.Root ?? ".", ".rook-minecraft-scratch")
            : Path.GetFullPath(scratchDirectory);
    }

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return operation switch
            {
                "instance.export" when input is InstanceExportInput export =>
                    await ExportAsync(export, ct).ConfigureAwait(false),
                "instance.import" when input is InstanceImportInput import =>
                    await ImportAsync(import, ct).ConfigureAwait(false),
                _ => ProductCommandResult.Failure(
                    $"Instance archive operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftInstanceArchiveException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            var code = operation == "instance.import"
                ? MinecraftInstanceArchive.ImportErrorCode
                : MinecraftInstanceArchive.ExportErrorCode;
            return ProductCommandResult.Refusal(code, exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ExportAsync(
        InstanceExportInput input,
        CancellationToken ct)
    {
        if (_archive is null)
            return ProductCommandResult.Refusal(
                MinecraftInstanceArchive.ExportErrorCode,
                "Exporting an instance needs a kernel workspace.");
        if (!string.Equals(input.Format, "prism", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(input.Format, "multimc", StringComparison.OrdinalIgnoreCase))
            return ProductCommandResult.Refusal(
                MinecraftInstanceArchive.ExportErrorCode,
                $"Unsupported instance archive format '{input.Format}'; use prism.");

        var instance = await _instances.GetAsync(input.Instance, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var include = string.IsNullOrWhiteSpace(input.Include)
            ? null
            : input.Include.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var destination = Path.GetFullPath(input.File);
        MinecraftInstanceArchiveResult result;
        if (_selectedFiles is null)
        {
            result = await _archive.ExportAsync(
                instance,
                destination,
                new MinecraftInstanceExportOptions(input.Replace, include),
                ct).ConfigureAwait(false);
        }
        else
        {
            if (Directory.Exists(destination))
                return ProductCommandResult.Refusal(
                    MinecraftInstanceArchive.ExportErrorCode,
                    $"'{destination}' is a directory, not an archive path.");
            if (File.Exists(destination) && !input.Replace)
                return ProductCommandResult.Refusal(
                    MinecraftInstanceArchive.ExportErrorCode,
                    $"'{destination}' already exists; pass --replace to overwrite it.");
            var staged = SelectedFileStaging.CreateExportPath(_scratchDirectory, ".zip");
            var built = await _archive.ExportAsync(
                instance,
                staged,
                new MinecraftInstanceExportOptions(true, include),
                ct).ConfigureAwait(false);
            var exported = await SelectedFileStaging.ExportAsync(
                _selectedFiles, staged, destination, input.Replace, ct).ConfigureAwait(false);
            result = built with { File = exported.Path };
        }

        var fields = new[]
        {
            new ResultField("Instance", result.Instance),
            new ResultField("File", result.File),
            new ResultField("Format", result.Format),
            new ResultField("Minecraft", result.GameVersion),
            new ResultField("Loader", result.Loader ?? "vanilla"),
            new ResultField("Files", result.Files.ToString()),
            new ResultField("Size", Human(result.Bytes)),
            new ResultField("Skipped links", result.SkippedLinks.ToString()),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Instance exported", fields),
            new MinecraftInstanceArchiveExportView(
                result.Instance,
                result.File,
                result.Format,
                result.GameVersion,
                result.Loader,
                result.Files,
                result.Bytes,
                result.SkippedLinks));
    }

    private async Task<ProductCommandResult> ImportAsync(
        InstanceImportInput input,
        CancellationToken ct)
    {
        if (_archive is null)
            return ProductCommandResult.Refusal(
                MinecraftInstanceArchive.ImportErrorCode,
                "Importing an instance needs a kernel workspace.");
        var source = Path.GetFullPath(input.File);
        using var stagedInput = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var result = await _archive.ImportAsync(
            stagedInput.Path, input.Name, input.Replace, ct).ConfigureAwait(false);
        result = result with { Source = source };

        var fields = new List<ResultField>
        {
            new("Instance", result.Instance.Id),
            new("Name", result.Instance.DisplayName),
            new("Source", result.Source),
            new("Minecraft", result.GameVersion),
            new("Loader", result.Loader ?? "vanilla"),
            new(
                "Mode", result.Merged ? "merged into existing" : "created"),
            new("Files", result.Files.ToString()),
            new("Size", Human(result.Bytes)),
            new("Skipped links", result.SkippedLinks.ToString()),
        };
        fields.AddRange(result.Warnings.Select(warning => new ResultField("Warning", warning)));
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Instance imported", fields),
            new MinecraftInstanceArchiveImportView(
                result.Instance.Id,
                result.Instance.DisplayName,
                result.Source,
                result.GameVersion,
                result.Loader,
                result.Merged,
                result.Files,
                result.Bytes,
                result.SkippedLinks,
                result.Warnings));
    }

    private static string Human(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}
