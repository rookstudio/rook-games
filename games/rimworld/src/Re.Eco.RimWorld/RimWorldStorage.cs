using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld;

/// <summary>The kind of subject this ecosystem owns. One local install is one subject, so the id a
/// command names is the profile it applies rather than a machine path.</summary>
public static class RimWorldSubject
{
    /// <summary>Opaque subject kind; the platform never parses it.</summary>
    public const string Kind = "eco:rimworld/install";

    /// <summary>The one launch subject: the install itself rather than a stored profile. A colon is
    /// never valid in a profile name, so the id cannot collide with a user's saved profile.</summary>
    public const string InstallId = "install:local";
}

/// <summary>Declares the game tree the shared launch starts in, the two directories RimWorld
/// content lives in, and the user-owned tree nothing may write: the install itself (borrowed), the
/// game's own <c>Config</c> folder, the launcher's data root (profiles, settings and ModsConfig
/// backups), and the game's saves, which the person owns and the launcher never touches.</summary>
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
        var roots = new List<WritableRootDeclaration>();
        // The game tree is borrowed from its store or the person; declaring it here is what lets the
        // shared launch workflow grant the working area the process starts in.
        if (!string.IsNullOrWhiteSpace(install.GameDir))
            roots.Add(new WritableRootDeclaration(
                "fs", Path.GetFullPath(install.GameDir), Custody.Borrowed));
        roots.Add(new WritableRootDeclaration("fs", ConfigRoot(install), Custody.Owned));
        roots.Add(new WritableRootDeclaration(
            "fs", Path.GetFullPath(workspace.DataRoot), Custody.Owned));
        return new StorageBoundaryDeclaration(
            roots,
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
