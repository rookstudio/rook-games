using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Module.Minecraft;

/// <summary>Reclaims content-store blobs no installed instance, pack, mod set, managed runtime, or
/// snapshot still names.</summary>
[Command("re.product/minecraft.store.collect", Summary = "Reclaim unreachable content-store blobs",
    Description =
        "Delete content-store blobs no instance or platform save snapshot references. Runs as a "
        + "dry run that only reports what it would reclaim until --yes confirms it; reachable and "
        + "referenced blobs are never touched.",
    Examples = new[] { "rl minecraft store collect", "rl minecraft store collect --yes" })]
public sealed class StoreCollectCommand(IStoreOperations service)
    : ProductCommand<IStoreOperations, StoreCollectInput>(service, "store.collect");

/// <summary>Input for collecting the content store. A collection deletes blobs, so it is a dry run
/// that only reports what it would reclaim until <c>--yes</c> confirms it; reachable blobs are never
/// touched, and if the reachable set cannot be fully derived nothing is deleted.</summary>
public sealed record StoreCollectInput(
    [property: Flag("--yes", help:
        "Actually delete the unreachable blobs; without it the command is a dry run that only "
        + "reports what it would reclaim.", Effect = ParamEffect.Delete)]
    bool Confirmed = false);

/// <summary>Adds content-store maintenance commands to a plugin.</summary>
public static class StoreCommandRegistration
{
    /// <summary>Registers the store command group.</summary>
    public static void AddStoreCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<StoreCollectCommand, StoreCollectInput, ProductCommandResult>();
    }
}
