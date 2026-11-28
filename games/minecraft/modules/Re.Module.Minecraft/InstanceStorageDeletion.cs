using Re.Eco.Minecraft.Instances;
using Re.Kernel;

namespace Re.Module.Minecraft;

/// <summary>Removes one named instance's realm subtree from the kernel world. The durable descriptor
/// is deleted by the instance registry first; this is the file-side half of the same command, kept in
/// the composition root because only it knows where the world lives.</summary>
internal static class InstanceStorageDeletion
{
    /// <summary>Deletes the instance's storage root after confining the resolved path to the world.
    /// A corrupt or migrated descriptor must never turn "delete MyPack" into an arbitrary path
    /// removal.</summary>
    public static Task DeleteAsync(
        KernelWorkspace workspace,
        MinecraftInstance instance,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(instance);
        ct.ThrowIfCancellationRequested();

        var world = Path.GetFullPath(workspace.World);
        var target = Path.GetFullPath(Path.Combine(world, instance.StorageRoot));
        var prefix = world.EndsWith(Path.DirectorySeparatorChar)
            ? world
            : world + Path.DirectorySeparatorChar;
        if (string.Equals(target, world, StringComparison.Ordinal)
            || !target.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Instance storage '{instance.StorageRoot}' escapes the kernel world.");
        }

        if (Directory.Exists(target))
            Directory.Delete(target, recursive: true);
        return Task.CompletedTask;
    }
}
