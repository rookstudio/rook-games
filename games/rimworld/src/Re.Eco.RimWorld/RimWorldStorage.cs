using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>The kind of subject this ecosystem owns. One local install is one subject, so the id a
/// command names is the profile it applies rather than a machine path.</summary>
public static class RimWorldSubject
{
    /// <summary>Opaque subject kind; the platform never parses it.</summary>
    public const string Kind = "eco:rimworld/install";
}

/// <summary>Declares the two directories RimWorld content lives in and the user-owned tree nothing
/// may write: the game's own <c>Config</c> folder, the launcher's data root (profiles, settings and
/// ModsConfig backups), and the game's saves, which the person owns and the launcher never touches.</summary>
public sealed class RimWorldStorage(RimWorldWorkspace workspace) : IStorageBoundaryProvider
{
    /// <summary>The game's configuration folder, the root every <c>ModsConfig.xml</c> write is
    /// relative to. This is the same directory RimWorld itself reads at startup.</summary>
    /// <param name="install">The resolved install whose configuration root is used.</param>
    public static string ConfigRoot(RimWorldInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return Path.GetFullPath(Path.Combine(install.ConfigDir, "Config"));
    }

    /// <summary>The user-owned save folder, which the launcher declares sealed and never writes.</summary>
    /// <param name="install">The resolved install whose configuration root is used.</param>
    public static string SavesRoot(RimWorldInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        return Path.GetFullPath(Path.Combine(install.ConfigDir, "Saves"));
    }

    /// <summary>The declaration without a subject, for a command that already resolved the install.</summary>
    public StorageBoundaryDeclaration Describe()
    {
        var install = workspace.ResolveInstall();
        return new StorageBoundaryDeclaration(
            [
                new WritableRootDeclaration("fs", ConfigRoot(install), Custody.Owned),
                new WritableRootDeclaration(
                    "fs", Path.GetFullPath(workspace.DataRoot), Custody.Owned),
            ],
            [
                new SealedSubtreeDeclaration(
                    "fs", SavesRoot(install), "rimworld-user-saves", Custody.Borrowed),
            ]);
    }

    /// <inheritdoc />
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, RimWorldSubject.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a RimWorld install.", nameof(subject));
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Describe());
    }
}
