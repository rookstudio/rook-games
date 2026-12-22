using Re.GameKit;
using Re.GameKit.Installs;
using Re.Platform;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>The local state every Hytale command and the launch path share: discovery, durable
/// instances, offline profiles and the next command that moves setup forward.</summary>
public sealed class HytaleGame
{
    private readonly Func<bool> _isRunning;
    private readonly IPlayStats? _stats;
    private readonly IPlatformEnvironment? _environment;

    /// <summary>Creates the product over one durable state, one discovery source and the
    /// platform's Java runtime probe.</summary>
    public HytaleGame(
        HytaleState state,
        HytaleDiscovery discovery,
        IJavaRuntimeProbe javaProbe,
        Func<bool>? isRunning = null,
        IProcessQuery? processes = null,
        IPlayStats? stats = null,
        IPlatformEnvironment? environment = null)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        Discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        ArgumentNullException.ThrowIfNull(javaProbe);
        Java = new HytaleJava(javaProbe);
        Deployment = new HytaleContentDeployment(this);
        _stats = stats;
        _environment = environment;
        _isRunning = isRunning
            ?? (processes is null
                ? static () => false
                : () => ProcessProbe.IsRunning(processes, ["HytaleClient"]));
    }

    /// <summary>The durable state.</summary>
    public HytaleState State { get; }

    /// <summary>Whether a Hytale client process is running on this machine.</summary>
    public bool IsRunning => _isRunning();

    /// <summary>The platform's live Hytale sessions, filtered to registered instances. A broken
    /// play-time ledger is display evidence only and never hides a launch or a list.</summary>
    public async Task<IReadOnlyList<PlaySession>> RunningSessionsAsync(
        HytaleStateDocument document,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (_stats is null)
            return [];
        try
        {
            var known = document.Instances
                .Select(instance => instance.Id)
                .ToHashSet(StringComparer.Ordinal);
            return (await _stats.RunningAsync(ct).ConfigureAwait(false))
                .Where(session => string.Equals(
                        session.GameId, "eco:hytale", StringComparison.Ordinal)
                    && session.InstanceId is not null
                    && known.Contains(session.InstanceId))
                .ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>Whether one registered instance has a live platform session. Without a session
    /// ledger the coarse process probe remains the conservative answer.</summary>
    public async Task<bool> IsInstanceRunningAsync(
        string instanceId,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        if (_stats is null)
            return IsRunning;
        try
        {
            var running = await _stats.RunningAsync(ct).ConfigureAwait(false);
            return running.Any(session => string.Equals(
                    session.GameId, "eco:hytale", StringComparison.Ordinal)
                && string.Equals(session.InstanceId, instanceId, StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return IsRunning;
        }
    }

    /// <summary>The read-only discovery source.</summary>
    public HytaleDiscovery Discovery { get; }

    /// <summary>Java inspection through the platform probe.</summary>
    public HytaleJava Java { get; }

    /// <summary>The one deployment owner for this game's catalog-managed mods.</summary>
    public HytaleContentDeployment Deployment { get; }

    /// <summary>Reads every local fact a status page needs, without writing.</summary>
    public async Task<HytaleStatus> StatusAsync(CancellationToken ct = default)
    {
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var report = Discovery.Discover();
        var instance = document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, document.SelectedInstanceId, StringComparison.Ordinal))
            ?? (document.Instances.Count == 1 ? document.Instances[0] : null);
        var profile = document.Profiles.FirstOrDefault(item => string.Equals(
            item.Id, document.SelectedProfileId, StringComparison.Ordinal))
            ?? (document.Profiles.Count == 1 ? document.Profiles[0] : null);
        var java = instance?.JavaExecutable
            ?? FindCandidate(report, instance?.GameDirectory)?.JavaExecutable
            ?? HytaleJava.FindOnPath();
        var running = await RunningSessionsAsync(document, ct).ConfigureAwait(false);
        var status = new HytaleStatus(
            report,
            document.Instances,
            document.Profiles,
            document.SelectedInstanceId,
            document.SelectedProfileId,
            running.Count > 0 || _isRunning(),
            string.Empty,
            java,
            running);
        return status with { Next = HytaleNext.Command(status) };
    }

    /// <summary>Removes one instance after forgetting its deployment ownership. Forgetting first
    /// is what lets a reused instance id start with a clean engine record.</summary>
    public async Task<bool> RemoveInstanceAsync(
        string idOrName,
        bool deleteUserData,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        if (await IsInstanceRunningAsync(instance.Id, ct).ConfigureAwait(false))
        {
            throw new HytaleException(
                $"Hytale is running; close the client before removing instance "
                + $"'{instance.Name}'.");
        }

        await Deployment.ForgetAsync(instance.Id, ct).ConfigureAwait(false);
        DeleteOwnedIcon(instance.Id);
        return await State.RemoveInstanceAsync(idOrName, deleteUserData, ct).ConfigureAwait(false);
    }

    /// <summary>Renames one instance after resolving it by id, unique name, or the current
    /// selection.</summary>
    public async Task<HytaleInstance> RenameInstanceAsync(
        string? idOrName,
        string name,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        return await State.RenameInstanceAsync(instance.Id, name, ct).ConfigureAwait(false);
    }

    /// <summary>Sets or clears one instance's notes after resolving it by id, unique name, or the
    /// current selection.</summary>
    public async Task<HytaleInstance> SetInstanceNotesAsync(
        string? idOrName,
        string? notes,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        return await State.SetInstanceNotesAsync(instance.Id, notes, ct).ConfigureAwait(false);
    }

    /// <summary>Sets one launch environment variable on an instance.</summary>
    public async Task<HytaleInstance> SetInstanceEnvironmentAsync(
        string? idOrName,
        string name,
        string value,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        return await State.SetInstanceEnvironmentAsync(instance.Id, name, value, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Removes one launch environment variable, or every variable when name is null.</summary>
    public async Task<HytaleInstance> ClearInstanceEnvironmentAsync(
        string? idOrName,
        string? name,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        return await State.ClearInstanceEnvironmentAsync(instance.Id, name, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Sets or clears one instance's description.</summary>
    public async Task<HytaleInstance> SetInstanceDescriptionAsync(
        string? idOrName,
        string? description,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        return await State.SetInstanceDescriptionAsync(instance.Id, description, ct)
            .ConfigureAwait(false);
    }

    /// <summary>Copies a PNG/JPEG/WebP image into the launcher-owned instance directory and points
    /// the instance at it. The source is never moved or modified.</summary>
    public async Task<HytaleInstance> SetInstanceIconAsync(
        string? idOrName,
        string sourcePath,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        var source = Path.GetFullPath(sourcePath.Trim());
        if (!File.Exists(source))
            throw new HytaleException($"Icon file '{source}' does not exist.");
        var extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp"))
        {
            throw new HytaleException(
                "An instance icon must be a .png, .jpg, .jpeg or .webp image.");
        }
        if (new FileInfo(source).Length > 8L * 1024 * 1024)
        {
            throw new HytaleException(
                "An instance icon must be 8 MiB or smaller.");
        }

        var directory = OwnedInstanceDirectory(instance.Id);
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "icon" + extension);
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(source, temporary, overwrite: false);
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }

        foreach (var candidate in Directory.EnumerateFiles(directory, "icon.*"))
        {
            if (!string.Equals(
                candidate,
                target,
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
                File.Delete(candidate);
        }

        return await State.SetInstanceIconPathAsync(instance.Id, target, ct).ConfigureAwait(false);
    }

    /// <summary>Clears one instance's icon and removes the launcher-owned image.</summary>
    public async Task<HytaleInstance> ClearInstanceIconAsync(
        string? idOrName,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        var updated = await State.SetInstanceIconPathAsync(instance.Id, null, ct)
            .ConfigureAwait(false);
        DeleteOwnedIcon(instance.Id);
        return updated;
    }

    /// <summary>Moves one instance to a zero-based display position.</summary>
    public async Task<HytaleInstance> ReorderInstanceAsync(
        string? idOrName,
        int position,
        CancellationToken ct = default)
    {
        var instance = await ResolveInstanceAsync(idOrName, ct).ConfigureAwait(false);
        var ordered = await State.ReorderInstanceAsync(instance.Id, position, ct)
            .ConfigureAwait(false);
        return ordered.First(item => string.Equals(item.Id, instance.Id, StringComparison.Ordinal));
    }

    private void DeleteOwnedIcon(string instanceId)
    {
        var directory = OwnedInstanceDirectory(instanceId);
        if (!Directory.Exists(directory))
            return;
        foreach (var candidate in Directory.EnumerateFiles(directory, "icon.*"))
            File.Delete(candidate);
    }

    private string OwnedInstanceDirectory(string instanceId)
    {
        var root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(State.Root, "instances")));
        var directory = Path.GetFullPath(Path.Combine(root, instanceId));
        if (!directory.StartsWith(
            root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal))
        {
            throw new HytaleException(
                $"Instance id '{instanceId}' escapes the launcher-owned instance root.");
        }
        return directory;
    }

    /// <summary>Records the client build one instance now points at after a successful update.</summary>
    public Task<HytaleInstance> UpdateClientVersionAsync(
        string instanceId,
        int? build,
        string? versionName,
        CancellationToken ct = default) =>
        State.UpdateInstanceClientAsync(instanceId, build, versionName, ct);

    /// <summary>Resolves an instance by id, unique name, or the current selection.</summary>
    public async Task<HytaleInstance> ResolveInstanceAsync(
        string? reference,
        CancellationToken ct = default)
    {
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        return HytaleState.ResolveInstance(document, reference);
    }

    /// <summary>Resolves an offline profile by id, unique name, or the current selection.</summary>
    public async Task<HytaleProfile> ResolveProfileAsync(
        string? reference,
        CancellationToken ct = default)
    {
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        return HytaleState.ResolveProfile(document, reference);
    }

    /// <summary>Resolves one instance by its durable id; the launch subject uses this form.</summary>
    public async Task<HytaleInstance> InstanceByIdAsync(
        string id,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        return document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, id, StringComparison.Ordinal))
            ?? throw new HytaleInstanceNotFoundException(id);
    }

    /// <summary>Resolves the Java executable for one instance, falling back to the matching
    /// discovered runtime and then to the host's PATH.</summary>
    public async Task<string?> JavaForAsync(
        HytaleInstance instance,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ct.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(instance.JavaExecutable))
            return instance.JavaExecutable;
        var report = Discovery.Discover();
        return FindCandidate(report, instance.GameDirectory)?.JavaExecutable
            ?? HytaleJava.FindOnPath();
    }

    /// <summary>The shortest first-run path: register the preferred install and create a named
    /// offline profile, then select both.</summary>
    public async Task<HytaleInstance> SetupAsync(
        string name,
        string? sourceId,
        string? gameDirectory,
        string? userDataDirectory,
        string? javaExecutable,
        bool force,
        bool isolated = false,
        CancellationToken ct = default)
    {
        var profileName = HytaleNames.Profile(name);
        var report = Discovery.Discover();
        var candidate = ResolveCandidate(report, sourceId, gameDirectory);
        if (!candidate.Installed)
        {
            throw new HytaleException(
                $"Hytale's client was not found under '{candidate.GameDirectory}'. Run: "
                + "rl hytale install --allow-download (or install it with the official launcher), "
                + "then retry.");
        }

        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var profile = document.Profiles.FirstOrDefault(item => string.Equals(
            item.Name, profileName, StringComparison.OrdinalIgnoreCase))
            ?? await State.AddProfileAsync(profileName, null, select: true, ct).ConfigureAwait(false);
        if (!string.Equals(document.SelectedProfileId, profile.Id, StringComparison.Ordinal))
            await State.SelectProfileAsync(profile.Id, ct).ConfigureAwait(false);

        var existing = document.Instances.FirstOrDefault(item => string.Equals(
            item.GameDirectory, candidate.GameDirectory, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (string.IsNullOrWhiteSpace(existing.JavaExecutable)
                && !string.IsNullOrWhiteSpace(javaExecutable))
            {
                existing = await State.SetInstanceJavaAsync(existing.Id, javaExecutable, ct)
                    .ConfigureAwait(false);
            }
            await State.SelectInstanceAsync(existing.Id, ct).ConfigureAwait(false);
            return existing;
        }

        const string defaultId = "default";
        var conflict = document.Instances.FirstOrDefault(item => string.Equals(
            item.Id, defaultId, StringComparison.Ordinal));
        if (conflict is not null)
        {
            if (!force)
            {
                throw new HytaleException(
                    $"Instance '{defaultId}' already points at '{conflict.GameDirectory}'. Use "
                    + "'rl hytale instance add NAME --source ID' for another tree, or pass --force "
                    + "to replace the default record (its files are kept).");
            }
            await RemoveInstanceAsync(conflict.Id, deleteUserData: false, ct)
                .ConfigureAwait(false);
        }

        var java = ResolveJava(javaExecutable, candidate.JavaExecutable);
        var owned = isolated
            || (string.IsNullOrWhiteSpace(userDataDirectory)
                && string.IsNullOrWhiteSpace(candidate.UserDataDirectory));
        var userData = isolated
            ? State.OwnedUserData(defaultId)
            : ResolveUserData(userDataDirectory, candidate.UserDataDirectory, defaultId);
        if (owned)
            Directory.CreateDirectory(userData);
        var instance = new HytaleInstance(
            defaultId,
            "Hytale",
            candidate.Kind,
            candidate.GameDirectory,
            userData,
            owned,
            java,
            candidate.Branch,
            candidate.Build,
            candidate.VersionName,
            candidate.Id);
        return await State.AddInstanceAsync(instance, select: true, ct).ConfigureAwait(false);
    }

    /// <summary>Registers one named instance over a discovered or explicit game tree.</summary>
    public async Task<HytaleInstance> AddInstanceAsync(
        string name,
        string? sourceId,
        string? gameDirectory,
        string? userDataDirectory,
        string? javaExecutable,
        bool isolated = false,
        CancellationToken ct = default)
    {
        var displayName = InstanceName(name);
        var report = Discovery.Discover();
        var candidate = ResolveCandidate(report, sourceId, gameDirectory);
        if (!candidate.Installed)
        {
            throw new HytaleException(
                $"Hytale's client was not found under '{candidate.GameDirectory}'. Run: "
                + "rl hytale install --allow-download (or install it with the official launcher), "
                + "then retry.");
        }

        var java = ResolveJava(javaExecutable, candidate.JavaExecutable);
        var owned = isolated
            || (string.IsNullOrWhiteSpace(userDataDirectory)
                && string.IsNullOrWhiteSpace(candidate.UserDataDirectory));
        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var id = HytaleIds.Unique(
            HytaleIds.Slug(displayName),
            value => document.Instances.Any(item => string.Equals(
                item.Id, value, StringComparison.Ordinal)));
        var userData = isolated
            ? State.OwnedUserData(id)
            : ResolveUserData(userDataDirectory, candidate.UserDataDirectory, id);
        if (owned)
            Directory.CreateDirectory(userData);
        var instance = new HytaleInstance(
            id,
            displayName,
            candidate.Kind,
            candidate.GameDirectory,
            userData,
            owned,
            java,
            candidate.Branch,
            candidate.Build,
            candidate.VersionName,
            candidate.Id);
        return await State.AddInstanceAsync(instance, select: true, ct).ConfigureAwait(false);
    }

    /// <summary>Registers every installed HyPrism instance and imports its non-official profiles.
    /// Nothing outside the launcher's state is copied or modified.</summary>
    public async Task<HytaleImportResult> ImportHyprismAsync(CancellationToken ct = default)
    {
        var report = Discovery.Discover();
        var candidates = report.Installations
            .Where(item => string.Equals(item.Kind, "hyprism", StringComparison.Ordinal))
            .ToArray();
        if (candidates.Length == 0)
        {
            throw new HytaleException(
                "No HyPrism instances were found. Searched: "
                + string.Join(", ", report.Searched));
        }

        var document = await State.ReadAsync(ct).ConfigureAwait(false);
        var names = document.Instances
            .Select(item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directories = document.Instances
            .Select(item => item.GameDirectory)
            .ToHashSet(StringComparer.Ordinal);
        var instanceIds = document.Instances
            .Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var addedInstances = 0;
        var skippedInstances = 0;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!candidate.Installed || !directories.Add(candidate.GameDirectory))
            {
                skippedInstances++;
                continue;
            }

            var displayName = UniqueName(candidate.DisplayName, names);
            names.Add(displayName);
            var id = HytaleIds.Unique(
                $"hyprism-{HytaleIds.Slug(displayName)}",
                value => instanceIds.Contains(value));
            instanceIds.Add(id);
            var instance = new HytaleInstance(
                id,
                displayName,
                "hyprism",
                candidate.GameDirectory,
                candidate.UserDataDirectory ?? Path.Combine(candidate.GameDirectory, "UserData"),
                OwnsUserData: false,
                candidate.JavaExecutable,
                candidate.Branch,
                candidate.Build,
                candidate.VersionName,
                candidate.Id);
            await State.AddInstanceAsync(
                instance,
                select: document.Instances.Count == 0 && addedInstances == 0,
                ct).ConfigureAwait(false);
            addedInstances++;
        }

        var roots = candidates
            .Select(item => item.Root)
            .Where(root => !string.IsNullOrWhiteSpace(root))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var profileNames = document.Profiles
            .Select(item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var profileUuids = document.Profiles
            .Select(item => item.Uuid)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var addedProfiles = 0;
        var skippedProfiles = 0;
        var import = new HytaleHyprismImportSource();
        foreach (var root in roots)
        {
            var imported = import.Read(new LauncherImportContext(
                "hytale",
                _environment?.GetFolderPath(Environment.SpecialFolder.UserProfile)
                    ?? string.Empty,
                _environment?.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                    ?? string.Empty,
                Root: root),
                ct);
            foreach (var profile in imported.Profiles)
            {
                ct.ThrowIfCancellationRequested();
                if (profile.IsOfficial
                    || !profileNames.Add(profile.DisplayName)
                    || !profileUuids.Add(profile.ProfileId))
                {
                    skippedProfiles++;
                    continue;
                }

                await State.AddProfileAsync(
                    profile.DisplayName,
                    profile.ProfileId,
                    select: document.Profiles.Count == 0 && addedProfiles == 0,
                    ct).ConfigureAwait(false);
                addedProfiles++;
            }
        }

        return new HytaleImportResult(
            addedInstances,
            skippedInstances,
            addedProfiles,
            skippedProfiles,
            roots);
    }

    private static HytaleInstallCandidate? FindCandidate(
        HytaleDiscoveryReport report,
        string? gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory))
            return null;
        return report.Installations.FirstOrDefault(item => string.Equals(
            item.GameDirectory, gameDirectory, StringComparison.Ordinal));
    }

    private HytaleInstallCandidate ResolveCandidate(
        HytaleDiscoveryReport report,
        string? sourceId,
        string? gameDirectory)
    {
        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var full = Path.GetFullPath(gameDirectory.Trim());
            var found = report.Installations.FirstOrDefault(item => string.Equals(
                item.GameDirectory, full, StringComparison.Ordinal));
            if (found is not null)
                return found;
            if (Discovery.DescribeGameDirectory(full) is { } inspected)
                return inspected;
            return new HytaleInstallCandidate(
                "custom",
                "custom",
                "Hytale tree",
                Path.GetFileName(Path.TrimEndingDirectorySeparator(full)) is { Length: > 0 } name
                    ? name
                    : "Hytale",
                string.Empty,
                full,
                HytaleLayout.ClientExecutable(full),
                HytaleLayout.AssetsDirectory(full),
                HytaleLayout.AssetsArchive(full),
                null,
                "release",
                null,
                null,
                null,
                "Explicit game directory");
        }

        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            var reference = sourceId.Trim();
            return report.Installations.FirstOrDefault(item => string.Equals(
                item.Id, reference, StringComparison.Ordinal))
                ?? report.Installations.FirstOrDefault(item => string.Equals(
                    item.GameDirectory, reference, StringComparison.Ordinal))
                ?? throw new HytaleException(
                    $"No discovered Hytale install matches '{reference}'. Run: rl hytale "
                    + "instance discover");
        }

        return report.Preferred
            ?? throw new HytaleException(
                "No Hytale installation was found. Run: rl hytale install --allow-download, "
                + "install it with the official launcher, or pass --game-dir. "
                + $"Searched: {string.Join(", ", report.Searched)}");
    }

    private static string? ResolveJava(string? requested, string? discovered)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            var full = Path.GetFullPath(requested.Trim());
            if (!File.Exists(full))
                throw new HytaleException($"Java executable '{full}' does not exist.");
            return full;
        }

        return string.IsNullOrWhiteSpace(discovered) ? HytaleJava.FindOnPath() : discovered;
    }

    private string ResolveUserData(
        string? requested,
        string? discovered,
        string instanceId)
    {
        if (!string.IsNullOrWhiteSpace(requested))
            return Path.GetFullPath(requested.Trim());
        return string.IsNullOrWhiteSpace(discovered)
            ? State.OwnedUserData(instanceId)
            : Path.GetFullPath(discovered);
    }

    private static string InstanceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new HytaleException("A Hytale instance needs a name.");
        var trimmed = name.Trim();
        if (trimmed.Length > 64 || trimmed.Any(char.IsControl))
            throw new HytaleException("A Hytale instance name must be 1-64 printable characters.");
        return trimmed;
    }

    private static string UniqueName(string name, HashSet<string> names)
    {
        var baseName = string.IsNullOrWhiteSpace(name) ? "Hytale" : name.Trim();
        if (!names.Contains(baseName))
            return baseName;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{baseName} ({suffix})";
            if (!names.Contains(candidate))
                return candidate;
        }
    }

}

/// <summary>Chooses the one command a person should run next from local facts alone.</summary>
public static class HytaleNext
{
    /// <summary>The standalone installer or the official launcher can provide the client.</summary>
    public const string Install =
        "Run: rl hytale install --allow-download (or install it with the official launcher), "
        + "then retry";

    /// <summary>The setup command with the placeholder a person replaces.</summary>
    public const string Setup = "rl hytale setup --name NAME";

    /// <summary>The local offline launch.</summary>
    public const string Play = "rl hytale play --allow-launch";

    /// <summary>The exact next command, when the status names one that a surface can dispatch
    /// without parsing prose. Installation and the running-state advisory stay strings because
    /// they offer an alternative or no action.</summary>
    public static LauncherNextCommand? TypedCommand(HytaleStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.ClientInstalled || status.Running)
            return null;
        if (status.Instances.Count == 0)
            return new LauncherNextCommand("hytale setup", ["--name", "NAME"]);
        if (status.SelectedInstance is null)
            return new LauncherNextCommand("hytale instance use", ["NAME"]);
        if (HytaleClientMarker.TryReadFor(status.SelectedInstance.GameDirectory)?.PendingBuild is { })
            return new LauncherNextCommand(
                "game update apply",
                ["--game", "eco:hytale", "--instance", status.SelectedInstance.Id, "--yes",
                    "--allow-download"]);
        if (status.Profiles.Count == 0)
            return new LauncherNextCommand("hytale profile create", ["NAME"]);
        if (status.SelectedProfile is null)
            return new LauncherNextCommand("hytale profile use", ["NAME"]);
        if (!status.JavaFound)
            return new LauncherNextCommand("hytale java install", ["--allow-download"]);
        return new LauncherNextCommand("hytale play", ["--allow-launch"]);
    }

    /// <summary>Plans the next step from the current status.</summary>
    public static string Command(HytaleStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        if (!status.ClientInstalled)
            return Install;
        if (status.Instances.Count == 0)
            return Setup;
        if (status.SelectedInstance is null)
            return "rl hytale instance use NAME";
        if (HytaleClientMarker.TryReadFor(status.SelectedInstance.GameDirectory)?.PendingBuild is { })
        {
            return "rl game update apply --game eco:hytale --instance "
                + status.SelectedInstance.Id + " --yes --allow-download";
        }
        if (status.Profiles.Count == 0)
            return "rl hytale profile create NAME";
        if (status.SelectedProfile is null)
            return "rl hytale profile use NAME";
        if (!status.JavaFound)
            return "Install Java 25, or run: rl hytale setup --name NAME --java /path/to/java";
        if (status.Running)
            return "Hytale is already running; close it before starting another session";
        return Play;
    }
}
