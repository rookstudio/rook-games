using Re.Abi;
using Re.Eco.Minecraft.Content;
using Re.Eco.Minecraft.Instances;
using Re.GameKit;
using Re.Kernel;
using Re.Module.Sdk;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

internal sealed class ContentPackProductPlugin(
    KernelWorkspace? workspace,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.content-packs");
    private IStore? _store;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IContentPackOperations>(_ =>
            new ContentPackOperationsAdapter(Store(), workspace, selectedFiles, scratchDirectory));
        builder.AddCommandsFromAssembly(
            typeof(ContentPackProductPlugin).Assembly, typeof(IContentPackOperations));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private IStore Store() => _store ?? throw new InvalidOperationException(
        "The Minecraft content-pack store is not active.");
}

internal sealed class ContentPackOperationsAdapter(
    IStore store,
    KernelWorkspace? workspace,
    ISelectedFileAccess? selectedFiles = null,
    string? scratchDirectory = null) : IContentPackOperations
{
    private readonly MinecraftInstanceRegistry _instances = new(store);
    private readonly ISelectedFileAccess? _selectedFiles = selectedFiles;
    private readonly string _scratchDirectory = string.IsNullOrWhiteSpace(scratchDirectory)
        ? Path.Combine(workspace?.Root ?? ".", ".rook-minecraft-scratch")
        : Path.GetFullPath(scratchDirectory);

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
                ("resourcepack.list", ContentPackListInput value) =>
                    await ListAsync(value, ContentPackKind.Resource, ct),
                ("shaderpack.list", ContentPackListInput value) =>
                    await ListAsync(value, ContentPackKind.Shader, ct),
                ("resourcepack.add", ContentPackAddInput value) =>
                    await AddAsync(value, ContentPackKind.Resource, ct),
                ("shaderpack.add", ContentPackAddInput value) =>
                    await AddAsync(value, ContentPackKind.Shader, ct),
                ("resourcepack.remove", ContentPackRemoveInput value) =>
                    await RemoveAsync(value, ContentPackKind.Resource, ct),
                ("shaderpack.remove", ContentPackRemoveInput value) =>
                    await RemoveAsync(value, ContentPackKind.Shader, ct),
                ("resourcepack.enable", ContentPackToggleInput value) =>
                    await ToggleAsync(value, enabled: true, ct),
                ("resourcepack.disable", ContentPackToggleInput value) =>
                    await ToggleAsync(value, enabled: false, ct),
                ("resourcepack.order", ResourcePackOrderInput value) =>
                    await OrderAsync(value, ct),
                ("shaderpack.select", ContentPackToggleInput value) =>
                    await SelectShaderAsync(value, ct),
                ("shaderpack.disable", ContentPackDisableInput value) =>
                    await DisableShaderAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Content-pack operation '{operation}' is not available in this build."),
            };
        }
        catch (MinecraftShaderSelectionException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (MinecraftInstanceNotFoundException exception)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> ListAsync(
        ContentPackListInput input,
        ContentPackKind kind,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var packs = MinecraftContentPacks.List(root, kind);
        var label = kind == ContentPackKind.Resource ? "Resource packs" : "Shader packs";
        if (packs.Count == 0)
            return ProductCommandResult.Success(label, "none")
                with { Payload = new MinecraftContentPackListView(instance.Id, kind.ToString(), []) };

        var fields = packs.Select(pack => new ResultField(
            pack.Name,
            $"{(pack.Enabled ? "enabled" : "disabled")}; {pack.PackFormat?.ToString() ?? "no format"}; "
            + $"{Human(pack.SizeBytes)}"
            + (pack.Description is null ? string.Empty : $"; {pack.Description}")
            + (pack.Error is null ? string.Empty : $"; unreadable: {pack.Error}"))).ToArray();
        var view = ProductPresentation.Table(
            $"{label} of {instance.Id}",
            ["Name", "Selected", "Format", "Size", "Description"],
            packs.Select(pack => new[]
            {
                ProductPresentation.Cell(pack.Name),
                pack.Enabled
                    ? ProductPresentation.Cell("enabled", Emphasis.Positive)
                    : ProductPresentation.Cell("disabled", Emphasis.Muted),
                ProductPresentation.Cell(pack.PackFormat?.ToString() ?? "—", Emphasis.Muted),
                ProductPresentation.Cell(Human(pack.SizeBytes), Emphasis.Muted),
                pack.Error is null
                    ? ProductPresentation.Cell(pack.Description)
                    : ProductPresentation.Cell(pack.Error, Emphasis.Warning),
            }));
        return new RichProductResult(
            true, fields, view,
            new MinecraftContentPackListView(
                instance.Id, kind.ToString(), packs.Select(View).ToArray()));
    }

    private async Task<ProductCommandResult> AddAsync(
        ContentPackAddInput input,
        ContentPackKind kind,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        var source = Path.GetFullPath(input.File);
        using var staged = await MinecraftStagedInput.StageAsync(
            source, _selectedFiles, _scratchDirectory, ct).ConfigureAwait(false);
        var pack = await MinecraftContentPacks.AddAsync(
            root, kind, staged.Path, input.Name ?? Path.GetFileName(source), input.Replace, ct);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Pack", pack.Name),
            new ResultField("Size", Human(pack.SizeBytes)),
            new ResultField("Format", pack.PackFormat?.ToString() ?? "unknown"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Pack added", fields), View(pack));
    }

    private async Task<ProductCommandResult> RemoveAsync(
        ContentPackRemoveInput input,
        ContentPackKind kind,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        if (MinecraftContentPacks.List(root, kind)
                .All(pack => !string.Equals(pack.Name, input.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var message = $"Instance '{instance.Id}' has no "
                + $"{(kind == ContentPackKind.Resource ? "resource" : "shader")} pack '{input.Name}'.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", "minecraft.contentpack.not-found"),
                    new ResultField("Error", message)],
                new MinecraftContentPackRemovalView(instance.Id, input.Name, Removed: false))
            {
                Error = new ProductError("minecraft.contentpack.not-found", message),
            };
        }
        if (!input.Confirmed)
        {
            var message = $"Deleting pack '{input.Name}' is permanent; re-run with --yes to proceed.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error code", "minecraft.contentpack.consent"),
                    new ResultField("Error", message)],
                new MinecraftContentPackRemovalView(instance.Id, input.Name, Removed: false))
            {
                Error = new ProductError("minecraft.contentpack.consent", message),
            };
        }
        MinecraftContentPacks.Remove(root, kind, input.Name);
        return new ProductCommandResult(
            true,
            [new ResultField("Instance", instance.Id), new ResultField("Removed", input.Name)],
            new MinecraftContentPackRemovalView(instance.Id, input.Name, Removed: true));
    }

    private async Task<ProductCommandResult> ToggleAsync(
        ContentPackToggleInput input,
        bool enabled,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        MinecraftContentPacks.SetResourceEnabled(root, input.Name, enabled);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Pack", input.Name),
            new ResultField("Selected", enabled ? "yes" : "no"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel(
                enabled ? "Resource pack enabled" : "Resource pack disabled", fields),
            new MinecraftContentPackToggleView(instance.Id, input.Name, enabled));
    }

    private async Task<ProductCommandResult> OrderAsync(
        ResourcePackOrderInput input,
        CancellationToken ct)
    {
        if (input.Index is not { } index)
            return ProductCommandResult.Failure(
                "A priority index is required; pass --index N, where 0 is the highest priority.");
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        MinecraftContentPacks.SetResourceIndex(root, input.Name, index);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Pack", input.Name),
            new ResultField("Index", index.ToString()),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Resource pack reordered", fields),
            new MinecraftContentPackOrderView(instance.Id, input.Name, index));
    }

    private async Task<ProductCommandResult> SelectShaderAsync(
        ContentPackToggleInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        MinecraftContentPacks.SelectShader(root, input.Name);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Pack", input.Name),
            new ResultField("Selected", "yes"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Shader pack selected", fields),
            new MinecraftShaderSelectionView(instance.Id, input.Name));
    }

    private async Task<ProductCommandResult> DisableShaderAsync(
        ContentPackDisableInput input,
        CancellationToken ct)
    {
        var (instance, root) = await ResolveAsync(input.Instance, ct);
        MinecraftContentPacks.DisableShader(root);
        var fields = new[]
        {
            new ResultField("Instance", instance.Id),
            new ResultField("Shaders", "disabled"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Shaders disabled", fields),
            new MinecraftShaderDisableView(instance.Id, Disabled: true));
    }

    private async Task<(MinecraftInstance Instance, string Root)> ResolveAsync(
        string? requested,
        CancellationToken ct)
    {
        if (workspace is null)
            throw new InvalidOperationException("Content packs need a kernel workspace.");
        var instance = requested is null
            ? await _instances.SelectedAsync(ct).ConfigureAwait(false)
            : await _instances.GetAsync(requested, ct).ConfigureAwait(false);
        if (instance is null)
        {
            throw new InvalidOperationException(
                requested is null
                    ? "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE."
                    : $"Minecraft instance '{requested}' does not exist.");
        }
        return (instance, PathSafety.CombineWithin(workspace.World, instance.StorageRoot));
    }

    private static MinecraftContentPackView View(MinecraftContentPack pack) => new(
        pack.Name,
        pack.Kind.ToString(),
        pack.SizeBytes,
        pack.PackFormat,
        pack.Description,
        pack.Enabled,
        pack.Error);

    private static string Human(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MiB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GiB",
    };
}

/// <summary>One content pack in the typed listing.</summary>
internal sealed record MinecraftContentPackView(
    string Name,
    string Kind,
    long SizeBytes,
    int? PackFormat,
    string? Description,
    bool Enabled,
    string? Error);

/// <summary>The packs of one instance and kind.</summary>
internal sealed record MinecraftContentPackListView(
    string Instance,
    string Kind,
    IReadOnlyList<MinecraftContentPackView> Packs);

/// <summary>The typed result of removing one content pack file.</summary>
public sealed record MinecraftContentPackRemovalView(string InstanceId, string Name, bool Removed);

/// <summary>The typed result of enabling or disabling one content pack.</summary>
public sealed record MinecraftContentPackToggleView(string InstanceId, string Name, bool Enabled);

/// <summary>The typed result of reordering one resource pack.</summary>
public sealed record MinecraftContentPackOrderView(string InstanceId, string Name, int Index);

/// <summary>The typed result of selecting a shader pack.</summary>
public sealed record MinecraftShaderSelectionView(string InstanceId, string Name);

/// <summary>The typed result of disabling shaders.</summary>
public sealed record MinecraftShaderDisableView(string InstanceId, bool Disabled);
