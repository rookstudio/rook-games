using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Module.Minecraft;

/// <summary>Resource-pack and shader-pack files under an instance, with confined add/remove and the
/// one options.txt selection Minecraft understands.</summary>
internal interface IContentPackOperations : IProductOperations;

[Payload(typeof(MinecraftContentPackListView))]
[Command("re.product/minecraft.resourcepack.list", Summary = "List resource packs",
    Examples = new[] { "rl minecraft resourcepack list", "rl minecraft resourcepack list --instance MyPack" })]
internal sealed class ResourcePackListCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackListInput>(service, "resourcepack.list");

[Payload(typeof(MinecraftContentPackListView))]
[Command("re.product/minecraft.shaderpack.list", Summary = "List shader packs",
    Examples = new[] { "rl minecraft shaderpack list" })]
internal sealed class ShaderPackListCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackListInput>(service, "shaderpack.list");

/// <summary>Input for listing either pack kind.</summary>
public sealed record ContentPackListInput(
    [property: Option("--instance", help: "Instance whose packs to list; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

[Payload(typeof(MinecraftContentPackView))]
[Command("re.product/minecraft.resourcepack.add", Summary = "Add a resource pack",
    Examples = new[] { "rl minecraft resourcepack add MyPack.zip", "rl minecraft resourcepack add MyPack.zip --name Better.zip --replace" })]
internal sealed class ResourcePackAddCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackAddInput>(service, "resourcepack.add");

[Payload(typeof(MinecraftContentPackView))]
[Command("re.product/minecraft.shaderpack.add", Summary = "Add a shader pack",
    Examples = new[] { "rl minecraft shaderpack add Complementary.zip" })]
internal sealed class ShaderPackAddCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackAddInput>(service, "shaderpack.add");

/// <summary>Input for adding a pack zip.</summary>
public sealed record ContentPackAddInput(
    [property: Argument("file", help: "Path to the pack zip.", Control = ParamControl.File)]
    string File,
    [property: Option("--name", help: "Name to store the pack under; defaults to the source file name.")]
    string? Name = null,
    [property: Flag("--replace", help: "Overwrite an existing pack with the same name.",
        Effect = ParamEffect.Write)]
    bool Replace = false,
    [property: Option("--instance", help: "Instance to add the pack to; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

[Payload(typeof(MinecraftContentPackRemovalView))]
[Command("re.product/minecraft.resourcepack.remove", Summary = "Remove a resource pack",
    Description = "Delete a resource pack file. Refuses to run without --yes.",
    Examples = new[] { "rl minecraft resourcepack remove MyPack.zip --yes" })]
internal sealed class ResourcePackRemoveCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackRemoveInput>(service, "resourcepack.remove");

[Payload(typeof(MinecraftContentPackRemovalView))]
[Command("re.product/minecraft.shaderpack.remove", Summary = "Remove a shader pack",
    Description = "Delete a shader pack file. Refuses to run without --yes.",
    Examples = new[] { "rl minecraft shaderpack remove Complementary.zip --yes" })]
internal sealed class ShaderPackRemoveCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackRemoveInput>(service, "shaderpack.remove");

/// <summary>Input for removing a pack by its stored file name.</summary>
public sealed record ContentPackRemoveInput(
    [property: Argument("name", help: "The pack file name as the listing shows it.")]
    string Name,
    [property: Option("--instance", help: "Instance that owns the pack; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null,
    [property: Flag("--yes", help: "Confirm the deletion; the command refuses without it.",
        Effect = ParamEffect.Delete)]
    bool Confirmed = false);

[Payload(typeof(MinecraftContentPackToggleView))]
[Command("re.product/minecraft.resourcepack.enable", Summary = "Enable a resource pack",
    Examples = new[] { "rl minecraft resourcepack enable MyPack.zip" })]
internal sealed class ResourcePackEnableCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackToggleInput>(service, "resourcepack.enable");

[Payload(typeof(MinecraftContentPackToggleView))]
[Command("re.product/minecraft.resourcepack.disable", Summary = "Disable a resource pack",
    Examples = new[] { "rl minecraft resourcepack disable MyPack.zip" })]
internal sealed class ResourcePackDisableCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackToggleInput>(service, "resourcepack.disable");

/// <summary>Input for selecting or unselecting a resource pack.</summary>
public sealed record ContentPackToggleInput(
    [property: Argument("name", help: "The pack file name as the listing shows it.")]
    string Name,
    [property: Option("--instance", help: "Instance that owns the pack; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

[Payload(typeof(MinecraftContentPackOrderView))]
[Command("re.product/minecraft.resourcepack.order", Summary = "Set resource-pack priority",
    Description = "Move an enabled resource pack to a position in the options.txt resourcePacks "
        + "array. Index 0 is the highest priority; other entries keep their relative order.",
    Examples = new[] { "rl minecraft resourcepack order MyPack.zip --index 0" })]
internal sealed class ResourcePackOrderCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ResourcePackOrderInput>(service, "resourcepack.order");

/// <summary>Input for moving an enabled resource pack within the options array.</summary>
public sealed record ResourcePackOrderInput(
    [property: Argument("name", help: "The pack file name as the listing shows it.")]
    string Name,
    [property: Option("--index", help: "Zero-based array position; 0 is the highest priority.",
        Effect = ParamEffect.Write)]
    int? Index = null,
    [property: Option("--instance", help: "Instance that owns the pack; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);

[Payload(typeof(MinecraftShaderSelectionView))]
[Command("re.product/minecraft.shaderpack.select", Summary = "Select a shader pack",
    Description = "Write the pack name into Iris or OptiFine's shader options file. The instance "
        + "must have launched once with that shader mod.",
    Examples = new[] { "rl minecraft shaderpack select Complementary.zip" })]
internal sealed class ShaderPackSelectCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackToggleInput>(service, "shaderpack.select");

[Payload(typeof(MinecraftShaderDisableView))]
[Command("re.product/minecraft.shaderpack.disable", Summary = "Disable shaders",
    Description = "Turn shaders off in Iris or OptiFine's options file while keeping the selected "
        + "pack where the format stores it.",
    Examples = new[] { "rl minecraft shaderpack disable" })]
internal sealed class ShaderPackDisableCommand(IContentPackOperations service)
    : ProductCommand<IContentPackOperations, ContentPackDisableInput>(service, "shaderpack.disable");

/// <summary>Input for turning shaders off without removing a pack.</summary>
public sealed record ContentPackDisableInput(
    [property: Option("--instance", help: "Instance whose shaders to disable; defaults to the selected one."),
        Completer(typeof(InstanceCompleter))]
    string? Instance = null);
