using Re.Eco.Minecraft.Instances;
using ReLib;
using ReLib.Engine.Abstractions.Install;
using ReLib.Engine.Abstractions.Java;
using ReLib.Engine.Abstractions.Process;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft;

/// <summary>Creates ReLib clients over this ecosystem's metadata source and resolves the same
/// profile for planning and starting, so both paths apply one set of merge and platform rules.</summary>
internal sealed class MinecraftEngine(
    HttpClient http,
    IMetaSource metadata,
    string metadataCache,
    IJavaRuntimeLocator? javaLocator = null)
{
    public async Task<LaunchProfile> ResolveAsync(
        IReadOnlyList<MetaComponentRef> roots,
        IReadOnlyList<MinecraftComponent>? components,
        CancellationToken ct)
    {
        var source = components is null || components.Count == 0
            ? metadata
            : MinecraftComponents.Overrides(metadata, components);
        using var client = Create(source: source);
        return await client.ResolveAsync(
            roots,
            ReLibClient.CreateDefaultEvaluationContext(),
            ct);
    }

    /// <summary>Describes the game-file install for a resolved profile as a pure, transcribable
    /// <see cref="InstallPlan"/> — every path relative to the instance root, so the caller turns
    /// each into its own governed effect rather than letting ReLib write. The asset index is fetched
    /// and cached under the metadata cache, never into the instance world, so planning stays
    /// side-effect-free; only the plan's relative paths are anchored at <paramref name="gameDirectory"/>.</summary>
    public async Task<InstallPlan> DescribeInstallAsync(
        LaunchProfile profile,
        string version,
        string gameDirectory,
        CancellationToken ct)
    {
        using var client = Create();
        var paths = new PathsConfig
        {
            GameDirectory = gameDirectory,
            LibrariesDirectory = $"{gameDirectory}/libraries",
            AssetsDirectory = $"{gameDirectory}/assets",
            ClientJarPath = $"{gameDirectory}/{version}.jar",
        };
        try
        {
            return await client.DescribeInstallAsync(
                profile, version, paths, assetIndexCacheDir: metadataCache, ct: ct);
        }
        catch (HttpRequestException ex)
        {
            // The asset index must be read at plan time to enumerate its objects; report the host's
            // own answer so an unreachable or missing index is a legible defect, not a raw transport
            // exception a person cannot act on.
            throw new InvalidOperationException(
                $"the asset index for version '{version}' could not be read: the host answered "
                + $"{(ex.StatusCode is { } status ? $"{(int)status} ({status})" : "an error")} "
                + $"for {profile.AssetIndex?.Url}", ex);
        }
        catch (InvalidDataException ex)
        {
            // The index did not match its published digest: an index nobody checked would be a
            // confident promise about the wrong bytes, and the platform would then hold the world
            // to them.
            throw new InvalidOperationException(
                $"the asset index for version '{version}' at {profile.AssetIndex?.Url} hashed to a "
                + "value other than the digest its manifest published, so nothing derived from it "
                + "can be promised", ex);
        }
    }

    /// <summary>Describes the native classifier jars ReLib selected for this profile, without
    /// reading the asset index. The same selection is reported by the install plan, so the launch's
    /// native target and the materialized tree are derived from one decision.</summary>
    public IReadOnlyList<NativeLibrarySource> DescribeNatives(
        LaunchProfile profile,
        string gameDirectory)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        using var client = Create();
        var paths = new PathsConfig
        {
            GameDirectory = gameDirectory,
            LibrariesDirectory = $"{gameDirectory}/libraries",
        };
        return client.DescribeNatives(profile, paths, gameDirectory);
    }

    public ReLibClient Create(
        IProcessLauncher? processLauncher = null,
        IJavaRuntimeLocator? locatorOverride = null,
        IMetaSource? source = null) =>
        ReLibClientFactory.Create(new ReLibClientOptions
        {
            HttpClient = http,
            Meta = new MetaConfig
            {
                Source = source ?? metadata,
                CacheDirectory = metadataCache,
            },
            // A managed launch supplies a locator that passes its confined runtime target through
            // ReLib's strict inspection unchanged; every other mode keeps the configured locator
            // (null in production, so ReLib discovers an installed runtime).
            Java = new JavaConfig { Locator = locatorOverride ?? javaLocator },
            Launch = new LaunchPipelineConfig { ProcessLauncher = processLauncher },
        });
}
