using System.Text.Json;
using Re.GameKit;
using Re.Platform;
using Re.Product;

namespace Re.Eco.Hytale;

/// <summary>The local state every Hytale command and the launch path share: discovery, durable
/// instances, offline profiles and the next command that moves setup forward.</summary>
public sealed class HytaleGame
{
    private readonly Func<bool> _isRunning;

    /// <summary>Creates the product over one durable state, one discovery source and the
    /// platform's Java runtime probe.</summary>
    public HytaleGame(
        HytaleState state,
        HytaleDiscovery discovery,
        IJavaRuntimeProbe javaProbe,
        Func<bool>? isRunning = null,
        IProcessQuery? processes = null)
    {
        State = state ?? throw new ArgumentNullException(nameof(state));
        Discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        ArgumentNullException.ThrowIfNull(javaProbe);
        Java = new HytaleJava(javaProbe);
        _isRunning = isRunning
            ?? (processes is null
                ? HytaleProcess.IsRunning
                : () => ProcessProbe.IsRunning(processes, ["HytaleClient"]));
    }

    /// <summary>The durable state.</summary>
    public HytaleState State { get; }

    /// <summary>The read-only discovery source.</summary>
    public HytaleDiscovery Discovery { get; }

    /// <summary>Java inspection through the platform probe.</summary>
    public HytaleJava Java { get; }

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
        var status = new HytaleStatus(
            report,
            document.Instances,
            document.Profiles,
            document.SelectedInstanceId,
            document.SelectedProfileId,
            _isRunning(),
            string.Empty,
            java);
        return status with { Next = HytaleNext.Command(status) };
    }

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
            await State.RemoveInstanceAsync(conflict.Id, deleteUserData: false, ct)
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
        foreach (var root in roots)
        {
            foreach (var profile in ReadHyprismProfiles(root))
            {
                ct.ThrowIfCancellationRequested();
                if (profile.IsOfficial
                    || !profileNames.Add(profile.Name)
                    || !profileUuids.Add(profile.Uuid))
                {
                    skippedProfiles++;
                    continue;
                }

                await State.AddProfileAsync(
                    profile.Name,
                    profile.Uuid,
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

    private static IEnumerable<(string Name, string Uuid, bool IsOfficial)> ReadHyprismProfiles(
        string root)
    {
        var path = new[] { "Profiles.json", "profiles.json" }
            .Select(name => Path.Combine(root, "Profiles", name))
            .FirstOrDefault(File.Exists);
        if (path is null)
            yield break;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            yield break;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                yield break;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object
                    || !TryString(element, "Name", out var name)
                    || !TryString(element, "UUID", out var uuid)
                    || string.IsNullOrWhiteSpace(name)
                    || string.IsNullOrWhiteSpace(uuid))
                {
                    continue;
                }
                string cleanName;
                string cleanUuid;
                try
                {
                    cleanName = HytaleNames.Profile(name);
                    cleanUuid = HytaleNames.Uuid(uuid);
                }
                catch (HytaleException)
                {
                    continue;
                }
                yield return (cleanName, cleanUuid, TryBool(element, "IsOfficial", out var official)
                    && official);
            }
        }
    }

    private static bool TryString(JsonElement element, string name, out string? value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)
                && property.Value.ValueKind == JsonValueKind.String)
            {
                value = property.Value.GetString();
                return true;
            }
        }

        value = null;
        return false;
    }

    private static bool TryBool(JsonElement element, string name, out bool value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                continue;
            if (property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                value = property.Value.GetBoolean();
                return true;
            }
        }

        value = false;
        return false;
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
