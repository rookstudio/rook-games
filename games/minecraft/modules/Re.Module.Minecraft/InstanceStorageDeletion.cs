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
    /// removal, and no component below the world may be a symbolic link or reparse point, so a link
    /// is refused rather than followed outside the world.</summary>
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
        if (!StrictlyBelow(world, target))
        {
            throw new InvalidOperationException(
                $"Instance storage '{instance.StorageRoot}' escapes the kernel world.");
        }

        RefuseLinkedSegments(world, target, instance.StorageRoot);
        var resolved = ResolveTarget(target);
        if (!StrictlyBelow(world, resolved))
        {
            throw new InvalidOperationException(
                $"Instance storage '{instance.StorageRoot}' escapes the kernel world.");
        }

        if (Directory.Exists(resolved))
            Directory.Delete(resolved, recursive: true);
        return Task.CompletedTask;
    }

    private static bool StrictlyBelow(string root, string path)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return !string.Equals(path, root, StringComparison.Ordinal)
            && path.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>Refuses a target that is, or runs through, a symbolic link or reparse point below
    /// the kernel world. The world itself is trusted; every component below it is not, and checking
    /// each component means a link in the middle of the storage root is refused before the delete.</summary>
    private static void RefuseLinkedSegments(string world, string target, string storageRoot)
    {
        var relative = Path.GetRelativePath(world, target);
        var current = world;
        foreach (var segment in relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (Exception exception)
                when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                // Nothing is reachable below a missing component, so there is nothing to delete.
                return;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException(
                    $"Instance storage '{storageRoot}' traverses a symbolic link at '{current}'.");
            }
        }
    }

    /// <summary>Resolves a link at the target itself. The link walk above already refused one, so a
    /// live target resolves to itself; a missing target has no link to resolve.</summary>
    private static string ResolveTarget(string target)
    {
        if (!Directory.Exists(target) && !File.Exists(target))
            return target;
        var resolved = Directory.Exists(target)
            ? Directory.ResolveLinkTarget(target, returnFinalTarget: true)
            : File.ResolveLinkTarget(target, returnFinalTarget: true);
        return Path.GetFullPath(resolved?.FullName ?? target);
    }
}
