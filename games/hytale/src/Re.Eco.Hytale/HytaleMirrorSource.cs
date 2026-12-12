using Re.GameKit;

namespace Re.Eco.Hytale;

/// <summary>Adapts one stored Hytale mirror descriptor to the shared artifact-source seam. Both
/// the pattern and json-index descriptor forms are resolved by <see cref="HytaleMirrorResolver"/>,
/// so ranking, headers and transport validation stay platform-owned.</summary>
public sealed class HytaleMirrorSource : IArtifactSource, IArtifactSpeedTestSource
{
    private readonly HytaleMirrorResolver _resolver;
    private readonly string _descriptorJson;
    private readonly string _branch;
    private readonly IReadOnlyDictionary<string, string>? _headers;
    private readonly ArtifactSpeedTestOptions? _speedTest;

    /// <summary>Creates a source for one mirror and one patchline.</summary>
    public HytaleMirrorSource(
        HytaleMirrorResolver resolver,
        string id,
        string descriptorJson,
        string branch)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptorJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(branch);
        var policy = HytaleMirrorResolver.ReadPolicy(descriptorJson);
        Id = id.Trim();
        Priority = policy.Priority;
        Enabled = policy.Enabled;
        _headers = policy.Headers;
        _speedTest = policy.SpeedTest?.PingUri is { } ping
            ? new ArtifactSpeedTestOptions(
                ping,
                policy.SpeedTest.Timeout,
                policy.SpeedTest.SampleBytes,
                policy.Cache?.SpeedTestTtl ?? TimeSpan.FromMinutes(60),
                policy.Headers)
            : null;
        _descriptorJson = descriptorJson;
        _branch = branch.Trim();
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public int Priority { get; }

    /// <inheritdoc />
    public bool Enabled { get; }

    /// <inheritdoc />
    public ArtifactSpeedTestOptions? SpeedTest => _speedTest;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ArtifactBuild>> ListAsync(CancellationToken ct = default)
    {
        var versions = await _resolver.ListVersionsAsync(_descriptorJson, _branch, ct)
            .ConfigureAwait(false);
        return versions
            .Select(version => new ArtifactBuild(
                version,
                HytaleInstaller.NumericBuild(version),
                null,
                null,
                null,
                _headers))
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<ArtifactBuild> ResolveAsync(
        string? version = null,
        CancellationToken ct = default)
    {
        var build = await _resolver.ResolveAsync(_descriptorJson, _branch, version, ct)
            .ConfigureAwait(false);
        return new ArtifactBuild(
            build.Version,
            HytaleInstaller.NumericBuild(build.Version),
            null,
            build.DownloadUri,
            build.Sha256,
            build.Headers ?? _headers);
    }
}
