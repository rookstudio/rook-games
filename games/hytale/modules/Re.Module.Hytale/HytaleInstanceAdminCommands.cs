using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>Instance rename and note use cases exposed to the separate admin surface.</summary>
public interface IHytaleInstanceAdminOperations : IProductOperations;

/// <summary>Renames an instance or edits its free-form notes without touching its id or files.</summary>
internal sealed class HytaleInstanceAdminOperations(
    HytaleGame game,
    ISelectedFileAccess? selectedFiles = null,
    string? stagingRoot = null)
    : IHytaleInstanceAdminOperations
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
                ("hytale.instance.rename", HytaleInstanceRenameInput value) =>
                    await RenameAsync(value, ct),
                ("hytale.instance.note.set", HytaleInstanceNoteSetInput value) =>
                    await NotesAsync(value.Instance, value.Text, ct),
                ("hytale.instance.note.clear", HytaleInstanceNoteClearInput value) =>
                    await NotesAsync(value.Instance, notes: null, ct),
                ("hytale.instance.description.set", HytaleInstanceDescriptionSetInput value) =>
                    await DescriptionAsync(value.Instance, value.Text, ct),
                ("hytale.instance.description.clear", HytaleInstanceDescriptionClearInput value) =>
                    await DescriptionAsync(value.Instance, description: null, ct),
                ("hytale.instance.icon.set", HytaleInstanceIconSetInput value) =>
                    await IconAsync(value.Instance, value.Path, ct),
                ("hytale.instance.icon.clear", HytaleInstanceIconClearInput value) =>
                    await ClearIconAsync(value.Instance, ct),
                ("hytale.instance.env.set", HytaleInstanceEnvironmentSetInput value) =>
                    await EnvironmentAsync(value, ct),
                ("hytale.instance.env.clear", HytaleInstanceEnvironmentClearInput value) =>
                    await ClearEnvironmentAsync(value, ct),
                ("hytale.instance.move", HytaleInstanceMoveInput value) =>
                    await MoveAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale instance operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> RenameAsync(
        HytaleInstanceRenameInput input,
        CancellationToken ct)
    {
        var instance = await game.RenameInstanceAsync(input.Instance, input.Name, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> NotesAsync(
        string? instanceReference,
        string? notes,
        CancellationToken ct)
    {
        var instance = await game.SetInstanceNotesAsync(instanceReference, notes, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> DescriptionAsync(
        string? instanceReference,
        string? description,
        CancellationToken ct)
    {
        var instance = await game.SetInstanceDescriptionAsync(instanceReference, description, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> IconAsync(
        string? instanceReference,
        string path,
        CancellationToken ct)
    {
        using var staged = await HytaleSelectedFiles
            .StageAsync(selectedFiles, path, stagingRoot, ct)
            .ConfigureAwait(false);
        var instance = await game.SetInstanceIconAsync(instanceReference, staged.Path, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> ClearIconAsync(
        string? instanceReference,
        CancellationToken ct)
    {
        var instance = await game.ClearInstanceIconAsync(instanceReference, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> EnvironmentAsync(
        HytaleInstanceEnvironmentSetInput input,
        CancellationToken ct)
    {
        var instance = await game.SetInstanceEnvironmentAsync(
            input.Instance, input.Name, input.Value, ct).ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> ClearEnvironmentAsync(
        HytaleInstanceEnvironmentClearInput input,
        CancellationToken ct)
    {
        var instance = await game.ClearInstanceEnvironmentAsync(
            input.Instance, input.Name, ct).ConfigureAwait(false);
        return Result(instance);
    }

    private async Task<ProductCommandResult> MoveAsync(
        HytaleInstanceMoveInput input,
        CancellationToken ct)
    {
        var position = Math.Max(1, input.Position) - 1;
        var instance = await game.ReorderInstanceAsync(input.Instance, position, ct)
            .ConfigureAwait(false);
        return Result(instance);
    }

    private static ProductCommandResult Result(HytaleInstance instance)
    {
        var fields = new List<ResultField>
        {
            new("Id", instance.Id),
            new("Name", instance.Name),
            new("Notes", instance.Notes ?? "none"),
            new("Description", instance.Description ?? "none"),
            new("Icon", instance.IconPath ?? "none"),
            new(
                "Environment",
                instance.Environment is null || instance.Environment.Count == 0
                    ? "none"
                    : string.Join(", ", instance.Environment.Select(
                        pair => $"{pair.Key}={pair.Value}"))),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale instance", fields),
            new HytaleInstanceEditView(
                instance.Id,
                instance.Name,
                instance.Notes,
                instance.Description,
                instance.IconPath,
                instance.Environment));
    }
}

/// <summary>One renamed or annotated instance as a machine surface reads it.</summary>
public sealed record HytaleInstanceEditView(
    string Id,
    string Name,
    string? Notes,
    string? Description = null,
    string? IconPath = null,
    IReadOnlyDictionary<string, string>? Environment = null);

/// <summary>Renames one instance without changing its id.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.rename", Summary = "Rename a Hytale instance",
    Examples = new[] { "rl hytale instance rename Play BetterName" })]
public sealed class HytaleInstanceRenameCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceRenameInput>(
        service, "hytale.instance.rename");

/// <summary>Input for renaming an instance.</summary>
public sealed record HytaleInstanceRenameInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Argument("name", help: "The new display name: 1-64 printable characters.")]
    string Name);

/// <summary>Sets one instance's free-form notes.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.note.set", Summary = "Set Hytale instance notes",
    Examples = new[] { "rl hytale instance note set \"keep this world offline\" --instance Play" })]
public sealed class HytaleInstanceNoteSetCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceNoteSetInput>(
        service, "hytale.instance.note.set");

/// <summary>Input for setting notes. A blank value clears them.</summary>
public sealed record HytaleInstanceNoteSetInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance,
    [property: Argument("text", help: "Free-form note text; at most 512 characters.")]
    string Text);

/// <summary>Clears one instance's notes.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.note.clear", Summary = "Clear Hytale instance notes",
    Examples = new[] { "rl hytale instance note clear --instance Play" })]
public sealed class HytaleInstanceNoteClearCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceNoteClearInput>(
        service, "hytale.instance.note.clear");

/// <summary>Input for clearing notes.</summary>
public sealed record HytaleInstanceNoteClearInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);


/// <summary>Sets one instance's description.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.description.set", Summary = "Set Hytale instance description",
    Examples = new[] { "rl hytale instance description set \"modded test world\" --instance Play" })]
public sealed class HytaleInstanceDescriptionSetCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceDescriptionSetInput>(
        service, "hytale.instance.description.set");

/// <summary>Input for setting a description. A blank value clears it.</summary>
public sealed record HytaleInstanceDescriptionSetInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance,
    [property: Argument("text", help: "Free-form description; at most 512 characters.")]
    string Text);

/// <summary>Clears one instance's description.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.description.clear", Summary = "Clear Hytale instance description",
    Examples = new[] { "rl hytale instance description clear --instance Play" })]
public sealed class HytaleInstanceDescriptionClearCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceDescriptionClearInput>(
        service, "hytale.instance.description.clear");

/// <summary>Input for clearing a description.</summary>
public sealed record HytaleInstanceDescriptionClearInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Copies a local image into the instance's launcher-owned icon slot.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.icon.set", Summary = "Set a Hytale instance icon",
    Examples = new[] { "rl hytale instance icon set ~/icon.png --instance Play" })]
public sealed class HytaleInstanceIconSetCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceIconSetInput>(
        service, "hytale.instance.icon.set");

/// <summary>Input for setting an icon.</summary>
public sealed record HytaleInstanceIconSetInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance,
    [property: Argument("path", help: "A PNG, JPEG or WebP image up to 8 MiB.",
        Control = ParamControl.File)]
    string Path);

/// <summary>Clears one instance's icon.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.icon.clear", Summary = "Clear a Hytale instance icon",
    Examples = new[] { "rl hytale instance icon clear --instance Play" })]
public sealed class HytaleInstanceIconClearCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceIconClearInput>(
        service, "hytale.instance.icon.clear");

/// <summary>Input for clearing an icon.</summary>
public sealed record HytaleInstanceIconClearInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Moves one instance to a display position.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.move", Summary = "Reorder a Hytale instance",
    Description = "Moves one instance to a one-based position in the durable display order.",
    Examples = new[] { "rl hytale instance move Play --position 1" })]
public sealed class HytaleInstanceMoveCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceMoveInput>(
        service, "hytale.instance.move");

/// <summary>Input for reordering one instance.</summary>
public sealed record HytaleInstanceMoveInput(
    [property: Argument("instance", help: "The instance id or name."),
        Completer(typeof(HytaleInstanceCompleter))]
    string Instance,
    [property: Option("--position", required: true, help:
        "One-based destination position in the instance list.")]
    int Position);


/// <summary>Sets one per-instance launch environment variable.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.env.set", Summary = "Set a Hytale launch environment variable",
    Examples = new[] { "rl hytale instance env set DRI_PRIME 1 --instance Play" })]
public sealed class HytaleInstanceEnvironmentSetCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceEnvironmentSetInput>(
        service, "hytale.instance.env.set");

/// <summary>Input for setting one environment variable.</summary>
public sealed record HytaleInstanceEnvironmentSetInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance,
    [property: Argument("name", help: "An ASCII environment variable name.")]
    string Name,
    [property: Argument("value", help: "A single-line value, at most 4096 characters.")]
    string Value);

/// <summary>Clears one environment variable, or every variable.</summary>
[Payload(typeof(HytaleInstanceEditView))]
[Command("re.product/hytale.instance.env.clear", Summary = "Clear Hytale launch environment",
    Examples = new[]
    {
        "rl hytale instance env clear DRI_PRIME --instance Play",
        "rl hytale instance env clear --instance Play",
    })]
public sealed class HytaleInstanceEnvironmentClearCommand(IHytaleInstanceAdminOperations service)
    : ProductCommand<IHytaleInstanceAdminOperations, HytaleInstanceEnvironmentClearInput>(
        service, "hytale.instance.env.clear");

/// <summary>Input for clearing environment variables.</summary>
public sealed record HytaleInstanceEnvironmentClearInput(
    [property: Option("--instance", help:
        "The instance id or name; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Option("--name", help:
        "The variable to remove; absent clears every per-instance variable.")]
    string? Name = null);
