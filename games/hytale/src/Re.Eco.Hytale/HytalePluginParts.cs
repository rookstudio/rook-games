using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Hytale;

/// <summary>Declares the game tree and user-data root one Hytale instance reaches. The game tree is
/// borrowed from the official launcher or another launcher; only user data this module created is
/// owned and deletable.</summary>
public sealed class HytaleStorage(HytaleGame game) : IStorageBoundaryProvider
{
    /// <inheritdoc />
    public async Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytalePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a Hytale instance.", nameof(subject));
        var instance = await game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var gameDirectory = Path.GetFullPath(instance.GameDirectory);
        var userData = Path.GetFullPath(instance.UserDataDirectory);
        var roots = new List<WritableRootDeclaration>
        {
            new("fs", gameDirectory, Custody.Borrowed),
        };
        if (!string.Equals(gameDirectory, userData, StringComparison.Ordinal))
            roots.Add(new WritableRootDeclaration(
                "fs",
                userData,
                instance.OwnsUserData ? Custody.Owned : Custody.Borrowed));

        return new StorageBoundaryDeclaration(
            roots,
            [
                Protected(userData, "Saves", "hytale-user-worlds"),
                Protected(userData, "Mods", "hytale-user-mods"),
                Protected(userData, "Logs", "hytale-diagnostic-logs"),
                Protected(userData, "CachedPlayerSkins", "hytale-user-skins"),
                Protected(userData, "CachedAvatarPreviews", "hytale-user-avatars"),
            ]);
    }

    private static SealedSubtreeDeclaration Protected(
        string root,
        string subtree,
        string reason) =>
        new("fs", Path.Combine(root, subtree), reason, Custody.Borrowed);
}

/// <summary>Names the byte-exact snapshot scope for one Hytale instance: worlds and installed
/// mods. Logs, caches and the game tree itself are deliberately excluded.</summary>
public sealed class HytaleSnapshots(HytaleGame game) : ISnapshotable
{
    /// <inheritdoc />
    public async Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytalePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a Hytale instance.", nameof(subject));
        var instance = await game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var userData = Path.GetFullPath(instance.UserDataDirectory);
        var targets = new List<string>();
        foreach (var name in new[] { "Saves", "Mods" })
        {
            var path = Path.Combine(userData, name);
            if (Directory.Exists(path))
                targets.Add(path);
        }

        return new SnapshotPlan(
            targets,
            new Promises(Custody.Owned, Verification.ByteExact),
            [
                ("Logs", "diagnostic output, never personal state"),
                ("CachedPlayerSkins", "regenerable skin cache"),
                ("CachedAvatarPreviews", "regenerable avatar cache"),
            ]);
    }
}

/// <summary>Describes one Hytale instance as read-only settings so a GUI form never implies it can
/// mutate the game tree or the borrowed user data.</summary>
public sealed class HytaleSettings(HytaleGame game) : IPresentable
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HytalePlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException($"'{subject.Kind}' is not a Hytale instance.", nameof(subject));
        var instance = await game.InstanceByIdAsync(subject.Id, ct).ConfigureAwait(false);
        var document = await game.State.ReadAsync(ct).ConfigureAwait(false);
        var profile = document.Profiles.FirstOrDefault(item => string.Equals(
            item.Id, document.SelectedProfileId, StringComparison.Ordinal));
        return Project(instance, profile);
    }

    internal static IReadOnlyList<SettingField> Project(
        HytaleInstance instance,
        HytaleProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return
        [
            ReadOnly("name", "string", "Instance name", instance.Name),
            ReadOnly("source", "string", "Install source", instance.Source),
            ReadOnly("gameDirectory", "string", "Game directory", instance.GameDirectory),
            ReadOnly("userData", "string", "User data", instance.UserDataDirectory),
            ReadOnly("ownedUserData", "bool", "Launcher-owned user data",
                instance.OwnsUserData ? "true" : "false"),
            ReadOnly("branch", "string", "Patchline", instance.Branch),
            ReadOnly("build", "string", "Build", instance.Build),
            ReadOnly("versionName", "string", "Version", instance.VersionName),
            ReadOnly("description", "string", "Description", instance.Description),
            ReadOnly("icon", "string", "Icon", instance.IconPath),
            ReadOnly("java", "string", "Java 25 executable", instance.JavaExecutable),
            ReadOnly("offlineProfile", "string", "Selected offline profile",
                profile is null ? null : $"{profile.Name} ({profile.Uuid})"),
            ReadOnly("playedSeconds", "int", "Seconds played",
                instance.PlayedSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ReadOnly("lastPlayed", "string", "Last played",
                instance.LastPlayed?.ToString("u", System.Globalization.CultureInfo.InvariantCulture)),
        ];
    }

    private static SettingField ReadOnly(string name, string type, string label, string? value) =>
        new(name, type, label, value, Choices: null, ReadOnly: true);
}
