using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Eco.Hytale;
using Re.GameKit;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Module.Hytale;

/// <summary>World inspection and deletion use cases exposed to the separate world surface.</summary>
public interface IHytaleWorldOperations : IProductOperations;

/// <summary>Shows and deletes a Hytale world through the ecosystem's confined save access.</summary>
internal sealed class HytaleWorldOperations(HytaleGame game) : IHytaleWorldOperations
{
    private readonly HytaleWorlds _worlds = new(game);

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
                ("hytale.worlds.show", HytaleWorldShowInput value) =>
                    await ShowAsync(value, ct),
                ("hytale.worlds.delete", HytaleWorldDeleteInput value) =>
                    await DeleteAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Hytale world operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failed(HytaleProductError.Map(exception));
        }
    }

    private async Task<ProductCommandResult> ShowAsync(
        HytaleWorldShowInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var world = await _worlds.ShowAsync(instance.Id, input.World, ct).ConfigureAwait(false);
        var fields = Fields(world);
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel($"Hytale world {world.Name}", fields),
            new HytaleWorldView(
                instance.Id,
                world.Name,
                world.Path,
                world.LastWrite,
                world.SizeBytes,
                world.PreviewPath));
    }

    private async Task<ProductCommandResult> DeleteAsync(
        HytaleWorldDeleteInput input,
        CancellationToken ct)
    {
        var instance = await game.ResolveInstanceAsync(input.Instance, ct).ConfigureAwait(false);
        var world = await _worlds.DeleteAsync(instance.Id, input.World, input.Yes, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Name", world.Name),
            new("Path", DisplayText.Home(world.Path) ?? world.Path),
            new("Size", Size(world.SizeBytes)),
            new("Deleted", "yes"),
            new("Next", "rl hytale worlds list"),
        };
        return new RichProductResult(
            true,
            fields,
            ProductPresentation.Panel("Hytale world deleted", fields),
            new HytaleWorldDeleteView(
                instance.Id,
                world.Name,
                world.Path,
                world.SizeBytes,
                Deleted: true));
    }

    private static List<ResultField> Fields(HytaleWorldInfo world) =>
    [
        new("Name", world.Name),
        new("Path", DisplayText.Home(world.Path) ?? world.Path),
        new("Last write", LastWrite(world.LastWrite)),
        new("Size", Size(world.SizeBytes)),
        new("Preview", world.PreviewPath is null
            ? "none"
            : DisplayText.Home(world.PreviewPath) ?? world.PreviewPath),
    ];

    private static string LastWrite(DateTimeOffset? value) =>
        value?.ToString("u", CultureInfo.InvariantCulture) ?? "—";

    internal static string Size(long? bytes)
    {
        if (bytes is not { } value)
            return "—";
        if (value < 1024)
            return $"{value.ToString(CultureInfo.InvariantCulture)} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        var size = value / 1024d;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]}";
    }
}

/// <summary>One Hytale world as a machine surface reads it.</summary>
public sealed record HytaleWorldView(
    string InstanceId,
    string Name,
    string Path,
    DateTimeOffset? LastWrite,
    long? SizeBytes,
    string? PreviewPath);

/// <summary>One deleted Hytale world.</summary>
public sealed record HytaleWorldDeleteView(
    string InstanceId,
    string Name,
    string Path,
    long? SizeBytes,
    bool Deleted);

/// <summary>Shows one world's save folder, preview and measured size.</summary>
[Command("re.product/hytale.worlds.show", Summary = "Show a Hytale world",
    PayloadType = "HytaleWorldView",
    Execution = CommandExecution.ReadOnly,
    Examples = new[]
    {
        "rl hytale worlds show WorldA",
        "rl hytale worlds show WorldA --instance main",
    })]
public sealed class HytaleWorldsShowCommand(IHytaleWorldOperations service)
    : ProductCommand<IHytaleWorldOperations, HytaleWorldShowInput>(
        service, "hytale.worlds.show");

/// <summary>Input for showing one world.</summary>
public sealed record HytaleWorldShowInput(
    [property: Argument("world", help: "The world folder name under UserData/Saves.")]
    string World,
    [property: Option("--instance", help:
        "The instance id or name that owns the world; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null);

/// <summary>Permanently deletes one world save folder.</summary>
[Command("re.product/hytale.worlds.delete", Summary = "Delete a Hytale world",
    PayloadType = "HytaleWorldDeleteView",
    Description =
        "Permanently deletes one save folder under UserData/Saves. The client must be closed and "
        + "the command refuses without --yes.",
    Examples = new[] { "rl hytale worlds delete Play --instance main --yes" })]
public sealed class HytaleWorldsDeleteCommand(IHytaleWorldOperations service)
    : ProductCommand<IHytaleWorldOperations, HytaleWorldDeleteInput>(
        service, "hytale.worlds.delete");

/// <summary>Input for deleting one world.</summary>
public sealed record HytaleWorldDeleteInput(
    [property: Argument("world", help: "The world folder name under UserData/Saves.")]
    string World,
    [property: Option("--instance", help:
        "The instance id or name that owns the world; defaults to the selected instance."),
        Completer(typeof(HytaleInstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm deleting the world save folder permanently.",
        Effect = ParamEffect.Delete)]
    bool Yes = false);

/// <summary>Adds the world show/delete commands to a plugin.</summary>
public static class HytaleWorldCommandRegistration
{
    /// <summary>Registers the world inspection and deletion surface.</summary>
    public static void AddHytaleWorldCommands(this IPluginBuilder builder)
    {
        builder.AddCommandsFromAssembly(
            typeof(HytaleWorldCommandRegistration).Assembly,
            typeof(IHytaleWorldOperations));
    }
}
