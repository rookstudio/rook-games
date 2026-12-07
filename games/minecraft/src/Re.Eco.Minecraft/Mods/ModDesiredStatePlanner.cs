namespace Re.Eco.Minecraft.Mods;

/// <summary>Resolves publisher metadata into complete, validated, immutable desired revisions.</summary>
internal sealed class ModDesiredStatePlanner
{
    private static readonly string[] SupportedHashes = ["sha512", "sha256", "sha1"];
    private readonly IReadOnlyDictionary<string, IModMetadataProvider> _providers;

    public ModDesiredStatePlanner(IEnumerable<IModMetadataProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        _providers = providers.ToDictionary(
            provider => Required(provider.Provider, "provider name"),
            StringComparer.OrdinalIgnoreCase);
    }

    public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
        string provider,
        string query,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        Provider(provider).SearchAsync(query, minecraftVersion, loader, ct);

    public async Task<PendingModRevision> AddAsync(
        MinecraftModDesiredState current,
        string provider,
        string projectId,
        string minecraftVersion,
        string loader,
        string? pinnedVersion = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var root = new ModKey(provider, projectId);
        var requested = Roots(current);
        if (requested.ContainsKey(root))
            throw new ModResolutionException($"Mod '{root}' is already requested.");
        var pin = string.IsNullOrWhiteSpace(pinnedVersion) ? null : pinnedVersion.Trim();
        requested.Add(root, new RequestedModRoot(root.Provider, root.ProjectId, PinnedFileId: pin));
        var pending = await ResolveAsync(current, requested.Values, minecraftVersion, loader, ct)
            .ConfigureAwait(false);
        if (pin is null)
            return pending;

        // Persist the provider's canonical file id, not the spelling the person typed: the next
        // enable/disable/repair resolves the same file even if they pinned by version number.
        var fileId = pending.Lock.Mods
            .Single(mod => Key(mod.Artifact) == root)
            .Artifact.FileId;
        return pending with
        {
            State = pending.State with
            {
                Requested = pending.State.Requested
                    .Select(item => new ModKey(item.Provider, item.ProjectId) == root
                        ? item with { PinnedFileId = fileId }
                        : item)
                    .ToArray(),
            },
        };
    }

    /// <summary>Re-resolves an explicit requested set without persisting anything. The plan is a
    /// preview: the caller may compare it, but only the registry's change methods write durable
    /// state. A plan still validates every dependency, conflict and immutable artifact.</summary>
    public Task<PendingModRevision> PlanAsync(
        MinecraftModDesiredState current,
        IReadOnlyList<RequestedModRoot> roots,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(roots);
        return ResolveAsync(current, roots, minecraftVersion, loader, ct);
    }

    public Task<PendingModRevision> RemoveAsync(
        MinecraftModDesiredState current,
        string provider,
        string projectId,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var requested = Roots(current);
        var key = new ModKey(provider, projectId);
        if (!requested.Remove(key))
            throw new ModResolutionException($"Mod '{key}' is not requested.");
        return ResolveAsync(current, requested.Values, minecraftVersion, loader, ct);
    }

    public Task<PendingModRevision> EnableAsync(
        MinecraftModDesiredState current,
        string provider,
        string projectId,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        SetEnabledAsync(current, new(provider, projectId), true, minecraftVersion, loader, ct);

    public Task<PendingModRevision> DisableAsync(
        MinecraftModDesiredState current,
        string provider,
        string projectId,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default) =>
        SetEnabledAsync(current, new(provider, projectId), false, minecraftVersion, loader, ct);

    public Task<PendingModRevision> UpdateAsync(
        MinecraftModDesiredState current,
        string provider,
        string projectId,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var key = new ModKey(provider, projectId);
        var requested = Roots(current);
        if (!requested.TryGetValue(key, out var existing))
            throw new ModResolutionException($"Mod '{key}' is not requested.");
        // An explicit update means "bring this root to its newest compatible release"; keeping the
        // old pin would silently make the command a no-op.
        requested[key] = existing with { PinnedFileId = null };
        return ResolveAsync(current, requested.Values, minecraftVersion, loader, ct);
    }

    /// <summary>Re-resolves every requested root to its latest compatible artifact in one revision.
    /// A single-mod update already re-resolves the whole closure, so this is that resolve without a
    /// target — refused when nothing is requested, since there is nothing to bring current.</summary>
    public Task<PendingModRevision> UpdateAllAsync(
        MinecraftModDesiredState current,
        string minecraftVersion,
        string loader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        var requested = Roots(current);
        if (requested.Count == 0)
            throw new ModResolutionException("No mods are requested; nothing to update.");
        foreach (var key in requested.Keys.ToArray())
            requested[key] = requested[key] with { PinnedFileId = null };
        return ResolveAsync(current, requested.Values, minecraftVersion, loader, ct);
    }

    private async Task<PendingModRevision> ResolveAsync(
        MinecraftModDesiredState current,
        IEnumerable<RequestedModRoot> requestedRoots,
        string minecraftVersion,
        string loader,
        CancellationToken ct)
    {
        var roots = requestedRoots
            .Select(root => new RequestedModRoot(
                Required(root.Provider, "provider name"),
                Required(root.ProjectId, "project id"),
                root.Enabled,
                root.PinnedFileId))
            .OrderBy(root => new ModKey(root.Provider, root.ProjectId))
            .ToArray();
        if (roots.Select(root => new ModKey(root.Provider, root.ProjectId)).Distinct().Count()
            != roots.Length)
        {
            throw new ModResolutionException("Requested mod roots must be unique.");
        }
        var rootPins = roots.ToDictionary(
            root => new ModKey(root.Provider, root.ProjectId),
            root => root.PinnedFileId);
        var resolved = new Dictionary<ModKey, ModArtifact>();
        foreach (var root in roots.Where(root => root.Enabled))
        {
            foreach (var artifact in await ResolveClosureAsync(
                new(root.Provider, root.ProjectId), minecraftVersion, loader, rootPins, ct).ConfigureAwait(false))
            {
                var key = Key(artifact);
                if (resolved.TryGetValue(key, out var existing)
                    && (!string.Equals(existing.FileId, artifact.FileId, StringComparison.Ordinal)
                        || !string.Equals(existing.Version, artifact.Version, StringComparison.Ordinal)))
                {
                    throw new ModResolutionException($"Incompatible versions were resolved for '{key}'.");
                }
                resolved[key] = artifact;
            }
        }

        var pins = resolved.OrderBy(pair => pair.Key)
            .Select(pair => new ModPin(pair.Value))
            .ToArray();
        ValidateRelations(pins);
        var revision = checked(current.Revision + 1);
        var recipe = ModGeneration.Build(pins);
        var pending = new ResolvedModLock(revision, pins, recipe);
        return new PendingModRevision(current with
        {
            Revision = revision,
            Requested = roots,
            Pending = pending,
        }, recipe);
    }

    private async Task<IReadOnlyList<ModArtifact>> ResolveClosureAsync(
        ModKey root,
        string minecraftVersion,
        string loader,
        IReadOnlyDictionary<ModKey, string?> pins,
        CancellationToken ct)
    {
        var resolved = new Dictionary<ModKey, ModArtifact>();
        var visiting = new HashSet<ModKey>();
        var path = new Stack<ModKey>();

        async Task VisitAsync(ModKey key)
        {
            if (resolved.ContainsKey(key)) return;
            if (!visiting.Add(key))
            {
                var cycle = path.Reverse().Append(key).Select(value => value.ToString());
                throw new ModResolutionException("Required dependency cycle: " + string.Join(" -> ", cycle));
            }

            path.Push(key);
            var pin = pins.TryGetValue(key, out var requestedPin) ? requestedPin : null;
            var artifact = await LatestAsync(key, minecraftVersion, loader, pin, ct).ConfigureAwait(false);
            foreach (var dependency in artifact.Dependencies
                .Where(dependency => dependency.Relation == ModRelation.Required)
                .OrderBy(dependency => dependency.Provider, StringComparer.Ordinal)
                .ThenBy(dependency => dependency.ProjectId, StringComparer.Ordinal))
            {
                await VisitAsync(new(dependency.Provider, dependency.ProjectId)).ConfigureAwait(false);
            }
            path.Pop();
            visiting.Remove(key);
            resolved.Add(key, artifact);
        }

        await VisitAsync(root).ConfigureAwait(false);
        ValidateRelations(resolved.Values.Select(artifact => new ModPin(artifact)));
        return resolved.OrderBy(pair => pair.Key).Select(pair => pair.Value).ToList();
    }

    private async Task<ModArtifact> LatestAsync(
        ModKey key,
        string minecraftVersion,
        string loader,
        string? pinnedFileId,
        CancellationToken ct)
    {
        var versions = await Provider(key.Provider).GetVersionsAsync(key.ProjectId, ct)
            .ConfigureAwait(false);
        var compatible = versions
            .Where(version => Key(version) == key
                && version.Compatibility.Supports(minecraftVersion, loader));
        ModArtifact? artifact;
        if (pinnedFileId is null)
        {
            artifact = compatible
                .OrderByDescending(version => version.Rank)
                .ThenByDescending(version => version.Version, StringComparer.Ordinal)
                .ThenBy(version => version.FileId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (artifact is null)
                throw new ModResolutionException(
                    $"No version of '{key}' supports Minecraft '{minecraftVersion}' with '{loader}'.");
        }
        else
        {
            // A pin may be the provider's file id (the canonical stored form) or the version number a
            // person copied from the project page; both resolve to the same compatible artifact.
            artifact = compatible
                .Where(version => string.Equals(
                        version.FileId, pinnedFileId, StringComparison.Ordinal)
                    || string.Equals(version.Version, pinnedFileId, StringComparison.Ordinal))
                .OrderByDescending(version => version.Rank)
                .ThenBy(version => version.FileId, StringComparer.Ordinal)
                .FirstOrDefault();
            if (artifact is null)
                throw new ModResolutionException(
                    $"No version of '{key}' matches pinned version '{pinnedFileId}' for Minecraft "
                    + $"'{minecraftVersion}' with '{loader}'.");
        }
        ValidateArtifact(artifact);
        return artifact;
    }

    private static Dictionary<ModKey, RequestedModRoot> Roots(MinecraftModDesiredState current)
    {
        var result = new Dictionary<ModKey, RequestedModRoot>();
        foreach (var root in current.Requested)
        {
            var key = new ModKey(root.Provider, root.ProjectId);
            if (!result.TryAdd(key, root))
                throw new ModResolutionException($"Duplicate requested mod root '{key}'.");
        }
        return result;
    }

    private Task<PendingModRevision> SetEnabledAsync(
        MinecraftModDesiredState current,
        ModKey key,
        bool enabled,
        string minecraftVersion,
        string loader,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(current);
        var requested = Roots(current);
        if (!requested.TryGetValue(key, out var existing))
            throw new ModResolutionException($"Mod '{key}' is not requested.");
        requested[key] = existing with { Enabled = enabled };
        return ResolveAsync(current, requested.Values, minecraftVersion, loader, ct);
    }

    private static void ValidateRelations(IEnumerable<ModPin> pins)
    {
        var enabled = pins.Where(pin => pin.Enabled).ToDictionary(pin => Key(pin.Artifact));
        foreach (var pin in enabled.Values)
        foreach (var dependency in pin.Artifact.Dependencies)
        {
            var related = new ModKey(dependency.Provider, dependency.ProjectId);
            if (dependency.Relation == ModRelation.Required
                && (!enabled.TryGetValue(related, out var required) || !required.Enabled))
                throw new ModResolutionException($"'{Key(pin.Artifact)}' requires enabled mod '{related}'.");
            if (dependency.Relation == ModRelation.Conflicts && enabled.ContainsKey(related))
                throw new ModResolutionException($"'{Key(pin.Artifact)}' conflicts with '{related}'.");
        }
    }

    private IModMetadataProvider Provider(string provider)
    {
        if (!_providers.TryGetValue(Required(provider, "provider name"), out var value))
            throw new ModResolutionException($"Unknown mod provider '{provider}'.");
        return value;
    }

    internal static void ValidateArtifact(ModArtifact artifact)
    {
        if (!artifact.DependencyClosureKnown)
            throw new ModAuthorityException(
                $"'{Key(artifact)}' does not publish a provably complete dependency closure.");
        if (artifact.ExactSize <= 0)
            throw new ModAuthorityException($"'{Key(artifact)}' publishes no positive exact byte size.");
        Required(artifact.Provider, "provider name");
        Required(artifact.ProjectId, "project id");
        Required(artifact.FileId, "file id");
        Required(artifact.Version, "version");
        if (artifact.DownloadUrl is null || !artifact.DownloadUrl.IsAbsoluteUri
            || artifact.DownloadUrl.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(artifact.DownloadUrl.UserInfo))
            throw new ModAuthorityException(
                $"'{Key(artifact)}' publishes no official credential-free HTTPS download URL.");
        if (artifact.ProvenanceUrl is null || !artifact.ProvenanceUrl.IsAbsoluteUri
            || artifact.ProvenanceUrl.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(artifact.ProvenanceUrl.UserInfo))
            throw new ModAuthorityException($"'{Key(artifact)}' publishes no credential-free HTTPS provenance URL.");
        FileName(artifact.FileName);
        if (!SupportedHashes.Any(algorithm =>
            artifact.Hashes.TryGetValue(algorithm, out var digest) && ValidDigest(algorithm, digest)))
            throw new ModAuthorityException($"'{Key(artifact)}' publishes no supported digest.");
    }

    internal static (string Algorithm, string Digest) PreferredHash(ModArtifact artifact)
    {
        ValidateArtifact(artifact);
        foreach (var algorithm in SupportedHashes)
            if (artifact.Hashes.TryGetValue(algorithm, out var digest) && ValidDigest(algorithm, digest))
                return (algorithm, digest.ToLowerInvariant());
        throw new InvalidOperationException("Validated artifact has no preferred digest.");
    }

    private static bool ValidDigest(string algorithm, string digest)
    {
        var length = algorithm switch { "sha512" => 128, "sha256" => 64, "sha1" => 40, _ => 0 };
        return digest.Length == length && digest.All(Uri.IsHexDigit);
    }

    private static string FileName(string fileName)
    {
        Required(fileName, "file name");
        if (fileName != Path.GetFileName(fileName) || fileName is "." or ".."
            || fileName.Contains('/') || fileName.Contains('\\'))
            throw new ModResolutionException($"Unsafe mod file name '{fileName}'.");
        return fileName;
    }

    private static string Required(string value, string name) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new ModResolutionException($"A mod {name} is required.")
            : value;

    private static ModKey Key(ModArtifact artifact) => new(artifact.Provider, artifact.ProjectId);

    private readonly record struct ModKey : IComparable<ModKey>
    {
        public ModKey(string provider, string projectId)
        {
            Provider = Required(provider, "provider name");
            ProjectId = Required(projectId, "project id");
        }

        public string Provider { get; }
        public string ProjectId { get; }

        public int CompareTo(ModKey other)
        {
            var provider = StringComparer.Ordinal.Compare(Provider, other.Provider);
            return provider != 0 ? provider : StringComparer.Ordinal.Compare(ProjectId, other.ProjectId);
        }

        public override string ToString() => $"{Provider}:{ProjectId}";
    }
}
