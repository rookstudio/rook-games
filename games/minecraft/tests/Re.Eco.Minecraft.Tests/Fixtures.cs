using System.Net;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;
using MetaPlatform = ReLib.Meta.Abstractions.Platform;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests;

/// <summary>Declares the two vocabulary points this ecosystem contributes to, under the policies
/// <c>Re.Cli/PlatformVocabularyPlugin</c> declares them with - the trust floor above all, since a
/// fixture that declared a lower one would accept contributions the real host refuses. That the
/// copy still matches is what <c>ContributionTests</c> asserts by requiring every contribution to
/// be honored at the tier the composition root registers this ecosystem at.</summary>
internal sealed class VocabularyPlugin : IPlugin
{
    public static readonly PluginId Id = new("re.vocab");

    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds, Policy());
        builder.DefineExtensionPoint<SourceDeclaration>(VocabularyPoints.Sources, Policy());
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private static ExtensionPointPolicy Policy() => new(
        Cardinality.Many,
        Ordering.DeclarationOrder,
        OnConflict.AllHonored,
        MinimumTrust: TrustLevel.Signed,
        Wire: WireMode.Serializable);
}

/// <summary>A transport that answers from a table and records every address it was asked for. An
/// address nobody put in the table answers 404 rather than throwing, because that is what a wrong
/// url does in the world, and the recorded list is how a test proves a read never
/// happened.</summary>
internal sealed class CannedHttp : HttpMessageHandler
{
    private readonly Dictionary<string, byte[]> _canned = new(StringComparer.Ordinal);

    /// <summary>Every address asked for, in order.</summary>
    public List<string> Requested { get; } = [];

    /// <summary>Serves <paramref name="bytes"/> at <paramref name="url"/>.</summary>
    public CannedHttp Serve(string url, byte[] bytes)
    {
        _canned[url] = bytes;
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        Requested.Add(url);

        return Task.FromResult(_canned.TryGetValue(url, out var bytes)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

/// <summary>A metadata source that reads nothing: it answers for one component and, exactly as
/// Mojang's own source does, answers null for a uid it does not speak for.</summary>
internal sealed class FakeSource : IMetaSource
{
    private readonly IReadOnlyDictionary<(string Uid, string Version), MetaComponent> _components;

    public FakeSource(MetaComponent? component)
        : this(component is null ? [] : [component])
    {
    }

    public FakeSource(IReadOnlyList<MetaComponent> components) =>
        _components = components.ToDictionary(
            component => (component.Uid, component.Version));

    /// <summary>How many times the engine asked for a component, so a test can tell a read from a
    /// cache hit.</summary>
    public int Reads { get; private set; }

    public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<MetaComponentRef>>(_components.Values
            .Select(component => new MetaComponentRef
            {
                Uid = component.Uid,
                Version = component.Version,
            })
            .ToArray());

    public Task<MetaComponent?> GetComponentAsync(
        string uid, string version, CancellationToken ct = default)
    {
        Reads++;
        _components.TryGetValue((uid, version), out var component);
        return Task.FromResult(component);
    }
}

/// <summary>One Minecraft version in the shape the metadata engine merges, carrying every way a
/// plan has to reach for bytes: a client jar, a library that publishes a resolved url, one that
/// publishes only a coordinate, one that publishes a jar and natives beside it, and one that is
/// natives and nothing else.
///
/// <para>Each property here is a way this version can be wrong, so a refusal is one line in a test
/// instead of a second fixture that drifts from this one. The asset index digest is the real SHA-1
/// of the bytes served under it, because the ecosystem verifies metadata before it derives a
/// promise from it - a fixture with an invented digest could only ever prove the refusal.</para>
/// </summary>
internal sealed record Fake
{
    /// <summary>The version planned for, which is also the subject id and the granted
    /// area.</summary>
    public const string Version = "1.20.1";

    /// <summary>Digests the fixture promises by. Forty hex characters each, because the asset
    /// layout is derived from the first two of an object's own.</summary>
    public const string ClientSha1 = "c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1";

    public const string PlainSha1 = "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1";
    public const string CoordSha1 = "b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2b2";
    public const string LwjglSha1 = "d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3d3";
    public const string AssetOne = "aa11111111111111111111111111111111111111";
    public const string AssetTwo = "bb22222222222222222222222222222222222222";

    /// <summary>Where the client jar is published: on the payload host, which is a different
    /// declared source from the one the manifests come from.</summary>
    public const string ClientUrl = Layout.DataHost + "v1/objects/" + ClientSha1 + "/client.jar";

    /// <summary>Where the asset index is published.</summary>
    public const string AssetIndexUrl = Layout.MetaHost + "v1/packages/indexes/5.json";

    /// <summary>The library host, as the fixture's resolved urls use it.</summary>
    public static readonly string LibraryHost = MavenRepositories.LibrariesMinecraftNet;

    /// <summary>A library that publishes where its bytes are.</summary>
    public static readonly string PlainUrl =
        LibraryHost + "com/example/plain/1.0/plain-1.0.jar";

    /// <summary>A library that publishes a jar and native artifacts beside it.</summary>
    public static readonly string LwjglUrl =
        LibraryHost + "org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1.jar";

    /// <summary>The asset index body: three names, two objects. Two names sharing one object is
    /// the normal case, and it is what makes a plan name a target once.</summary>
    public static readonly byte[] AssetIndexBody = Encoding.UTF8.GetBytes(
        "{\"objects\":{"
        + "\"minecraft/lang/en_us.json\":{\"hash\":\"" + AssetTwo + "\",\"size\":2},"
        + "\"minecraft/sounds/ambient.ogg\":{\"hash\":\"" + AssetOne + "\",\"size\":1},"
        + "\"minecraft/sounds/ambient.copy.ogg\":{\"hash\":\"" + AssetOne + "\",\"size\":1}"
        + "}}");

    /// <summary>What the version manifest would publish for that body.</summary>
    public static readonly string AssetIndexSha1 =
        Convert.ToHexStringLower(SHA1.HashData(AssetIndexBody));

    /// <summary>The natives table both native-bearing libraries publish, covering every platform
    /// this repository builds on so the fixture answers the same question everywhere.</summary>
    public static readonly IReadOnlyDictionary<string, string> NativeNames =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["windows"] = "natives-windows",
            ["osx"] = "natives-macos",
            ["linux"] = "natives-linux",
        };

    /// <summary>The classified artifacts of the library that also publishes a jar.</summary>
    public static readonly IReadOnlyDictionary<string, ClassifierEntry> LwjglClassifiers =
        Classifiers(
            "org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1",
            windows: "e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5e5",
            osx: "e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6e6",
            linux: "e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4");

    /// <summary>The classified artifacts of the library that publishes nothing else.</summary>
    public static readonly IReadOnlyDictionary<string, ClassifierEntry> PlatformClassifiers =
        Classifiers(
            "org/lwjgl/lwjgl/lwjgl-platform/2.9.4/lwjgl-platform-2.9.4",
            windows: "f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8f8",
            osx: "f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9f9",
            linux: "f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7f7");

    /// <summary>The classifier this platform's native is published under, from the fixture's own
    /// table rather than from the ecosystem's resolution: that the two agree is the
    /// assertion.</summary>
    public static string NativeClassifier => MetaPlatform.OsFamily(MetaPlatform.OsName) switch
    {
        "windows" => "natives-windows",
        "osx" => "natives-macos",
        "linux" => "natives-linux",
        var other => throw new InvalidOperationException(
            $"the fixture publishes no native for the '{other}' family"),
    };

    /// <summary>The asset index id, which is what decides the on-disk layout: "legacy" and
    /// "pre-1.6" are the two Mojang used before the hash tree.</summary>
    public string AssetIndexId { get; init; } = "5";

    /// <summary>Whether the version publishes an asset index at all; the oldest do not.</summary>
    public bool PublishesAssets { get; init; } = true;

    /// <summary>Whether the client jar comes with an exact size.</summary>
    public bool PublishesClientSize { get; init; } = true;

    /// <summary>Whether the client jar comes with a digest to promise it by.</summary>
    public bool PublishesClientDigest { get; init; } = true;

    /// <summary>Whether the libraries come with digests to promise them by.</summary>
    public bool PublishesLibraryDigests { get; init; } = true;

    /// <summary>Where the first library says its bytes are; a host nobody declared has to be
    /// refused while it is still a plan.</summary>
    public string PlainUrlOverride { get; init; } = PlainUrl;

    /// <summary>A transport already serving this version's asset index, and nothing else.</summary>
    public CannedHttp Transport() => new CannedHttp().Serve(AssetIndexUrl, AssetIndexBody);

    /// <summary>A loader fragment whose main class and library prove multi-root merging.</summary>
    public static MetaComponent FabricComponent() => new()
    {
        Uid = WellKnownUids.Fabric,
        Version = "0.15.11",
        Kind = ComponentKind.Loader,
        Name = "Fabric Loader",
        Order = 10,
        Fragment = new LaunchFragment
        {
            MainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient",
            Tier = LaunchTier.Vanilla,
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "net.fabricmc:fabric-loader:0.15.11",
                    Url = LibraryHost + "net/fabricmc/fabric-loader/0.15.11/fabric-loader-0.15.11.jar",
                    Sha1 = "fab1fab1fab1fab1fab1fab1fab1fab1fab1fab1",
                    Size = 8,
                },
            ],
        },
    };

    /// <summary>A Quilt loader fragment. Quilt is a knot loader launched through the vanilla tier,
    /// exactly like Fabric, so a Quilt instance proves the same merge and the same addMods delivery
    /// under Quilt's own knot main class and property name.</summary>
    public static MetaComponent QuiltComponent() => new()
    {
        Uid = WellKnownUids.Quilt,
        Version = "0.26.0",
        Kind = ComponentKind.Loader,
        Name = "Quilt Loader",
        Order = 10,
        Fragment = new LaunchFragment
        {
            MainClass = "org.quiltmc.loader.impl.launch.knot.KnotClient",
            Tier = LaunchTier.Vanilla,
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "org.quiltmc:quilt-loader:0.26.0",
                    Url = LibraryHost + "org/quiltmc/quilt-loader/0.26.0/quilt-loader-0.26.0.jar",
                    Sha1 = "qui1qui1qui1qui1qui1qui1qui1qui1qui1qui1",
                    Size = 8,
                },
            ],
        },
    };

    /// <summary>A NeoForge loader fragment on the ModLauncher tier. Unlike a knot loader it scans
    /// <c>&lt;gameDir&gt;/mods</c> itself, so an instance pinning it proves the mod generation is
    /// projected into that directory rather than delivered by an addMods property.</summary>
    public static MetaComponent NeoForgeComponent() => new()
    {
        Uid = WellKnownUids.NeoForge,
        Version = "21.1.1",
        Kind = ComponentKind.Loader,
        Name = "NeoForge",
        Order = 10,
        Fragment = new LaunchFragment
        {
            MainClass = "cpw.mods.bootstraplauncher.BootstrapLauncher",
            Tier = LaunchTier.ModLauncher,
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "net.neoforged:neoforge:21.1.1",
                    Url = LibraryHost + "net/neoforged/neoforge/21.1.1/neoforge-21.1.1.jar",
                    Sha1 = "neo1neo1neo1neo1neo1neo1neo1neo1neo1neo1",
                    Size = 8,
                },
            ],
        },
    };

    /// <summary>A LiteLoader fragment on the LaunchWrapper tier (--tweakClass). Like Forge it scans
    /// <c>&lt;gameDir&gt;/mods</c> and has no addMods property, so an instance pinning it proves the
    /// generation is projected into that directory — the same delivery the ModLauncher loaders get.</summary>
    public static MetaComponent LiteLoaderComponent() => new()
    {
        Uid = WellKnownUids.LiteLoader,
        Version = "1.12.2",
        Kind = ComponentKind.Loader,
        Name = "LiteLoader",
        Order = 10,
        Fragment = new LaunchFragment
        {
            MainClass = "net.minecraft.launchwrapper.Launch",
            Tier = LaunchTier.LaunchWrapper,
            Libraries =
            [
                new LibraryEntry
                {
                    Name = "com.mumfrey:liteloader:1.12.2",
                    Url = LibraryHost + "com/mumfrey/liteloader/1.12.2/liteloader-1.12.2.jar",
                    Sha1 = "lite1lite1lite1lite1lite1lite1lite1lite1",
                    Size = 8,
                },
            ],
        },
    };

    /// <summary>One installable Modrinth artifact for this version: a real download address on a
    /// declared host, a real digest, an exact size and a Fabric-compatible game version, so a
    /// resolver can honestly accept it and a plan can honestly promise it.</summary>
    public static Re.Eco.Minecraft.Mods.ModArtifact ModArtifact(
        string projectId,
        long size = 4096,
        string loader = "fabric") => new(
        "modrinth",
        projectId,
        projectId + "-file",
        "1",
        new Uri($"https://cdn.modrinth.com/{projectId}.jar"),
        new Uri($"https://api.modrinth.com/v2/version/{projectId}"),
        new Dictionary<string, string> { ["sha512"] = new('a', 128) },
        size,
        projectId + ".jar",
        new([Version], [loader]),
        []);

    /// <summary>This version as a component the engine will merge.</summary>
    public MetaComponent Component() => new()
    {
        Uid = WellKnownUids.Minecraft,
        Version = Version,
        Kind = ComponentKind.Game,
        Name = "Minecraft",
        Order = -2,
        MainJarUrl = ClientUrl,
        MainJarSha1 = PublishesClientDigest ? ClientSha1 : null,
        MainJarSize = PublishesClientSize ? 24 : null,
        AssetIndex = PublishesAssets
            ? new AssetEntry
            {
                Id = AssetIndexId,
                Sha1 = AssetIndexSha1,
                Url = AssetIndexUrl,
                Size = AssetIndexBody.Length,
                TotalSize = 4,
            }
            : null,
        JavaRequirement = new JavaRequirement { MajorVersions = [17] },
        Fragment = new LaunchFragment
        {
            MainClass = "net.minecraft.client.main.Main",
            Tier = LaunchTier.Vanilla,
            GameArguments =
            [
                RuledArgument.FromValues("--username", "${auth_player_name}"),
                RuledArgument.FromValues("--uuid", "${auth_uuid}"),
                RuledArgument.FromValues("--accessToken", "${auth_access_token}"),
                RuledArgument.FromValues("--userType", "${user_type}"),
            ],
            Libraries = Libraries(),
        },
    };

    private static IReadOnlyDictionary<string, ClassifierEntry> Classifiers(
        string path, string windows, string osx, string linux) =>
        new Dictionary<string, ClassifierEntry>(StringComparer.Ordinal)
        {
            ["natives-windows"] = Classifier(path, "natives-windows", windows),
            ["natives-macos"] = Classifier(path, "natives-macos", osx),
            ["natives-linux"] = Classifier(path, "natives-linux", linux),
        };

    private static ClassifierEntry Classifier(string path, string classifier, string sha1) =>
        new()
        {
            Url = $"{LibraryHost}{path}-{classifier}.jar",
            Sha1 = sha1,
            Size = 7,
        };

    private IReadOnlyList<LibraryEntry> Libraries() =>
    [
        new LibraryEntry
        {
            Name = "com.example:plain:1.0",
            Url = PlainUrlOverride,
            Sha1 = PublishesLibraryDigests ? PlainSha1 : null,
            Size = 4,
        },
        new LibraryEntry
        {
            // No resolved url: where the bytes are has to come from the coordinate under a
            // repository base, which is the other half of how libraries are published.
            Name = "com.example:coord:2.0",
            Sha1 = PublishesLibraryDigests ? CoordSha1 : null,
            Size = 5,
        },
        new LibraryEntry
        {
            // A jar and a native beside it: one coordinate, two artifacts, two steps.
            Name = "org.lwjgl:lwjgl:3.3.1",
            Url = LwjglUrl,
            Sha1 = PublishesLibraryDigests ? LwjglSha1 : null,
            Size = 6,
            Natives = new NativeLibrarySpec { Natives = NativeNames },
            Classifiers = LwjglClassifiers,
        },
        new LibraryEntry
        {
            // Natives and nothing else - the LWJGL 2 platform jars are the whole class of them,
            // and asking for a main artifact here fetches a 404 under a promise.
            Name = "org.lwjgl.lwjgl:lwjgl-platform:2.9.4",
            Natives = new NativeLibrarySpec { Natives = NativeNames },
            Classifiers = PlatformClassifiers,
        },
    ];
}

/// <summary>The ecosystem as the platform reaches it: installed in a host at the tier the
/// composition root registers it at, its planner taken out of the host's own container rather than
/// constructed, over a metadata cache that goes away with the test.
///
/// <para>Nothing here touches the network. The metadata source answers from memory and the
/// transport answers from a table, which is the whole point: an ecosystem provable only against
/// Mojang's servers would be an ecosystem nobody can prove.</para></summary>
internal sealed class Ecosystem : IAsyncDisposable
{
    private readonly HttpClient _client;
    private readonly string _cache;
    private readonly MinecraftPlugin _plugin;

    private Ecosystem(
        TestHost host,
        MinecraftPlugin plugin,
        CannedHttp transport,
        HttpClient client,
        string cache)
    {
        Host = host;
        _plugin = plugin;
        Transport = transport;
        _client = client;
        _cache = cache;
    }

    /// <summary>The host the ecosystem is installed in.</summary>
    public TestHost Host { get; }

    /// <summary>The transport it was given, holding every address it asked for.</summary>
    public CannedHttp Transport { get; }

    /// <summary>The planner, resolved the way the kernel resolves one: out of the plugin's own
    /// container, by the contract the platform knows, and not one line about Minecraft.</summary>
    public IReconcilable Planner =>
        (IReconcilable)Host.Services(MinecraftPlugin.Id).GetService(typeof(IReconcilable))!;

    /// <summary>The process assembler, resolved from the ecosystem's private container.</summary>
    public ILaunchable Launch =>
        (ILaunchable)Host.Services(MinecraftPlugin.Id).GetService(typeof(ILaunchable))!;

    /// <summary>The snapshot describer, resolved the same way a third-party backup plugin would.</summary>
    public ISnapshotable Snapshots =>
        (ISnapshotable)Host.Services(MinecraftPlugin.Id).GetService(typeof(ISnapshotable))!;

    /// <summary>The settings describer, resolved over the presentable verb.</summary>
    public IPresentable Settings =>
        (IPresentable)Host.Services(MinecraftPlugin.Id).GetService(typeof(IPresentable))!;

    /// <summary>Starts a host over one version of the fixture, serving its asset index.</summary>
    public static Task<Ecosystem> StartAsync(Fake version) =>
        StartAsync(new FakeSource(version.Component()), version.Transport());

    /// <summary>Starts a fixture with a substituted ReLib Java locator.</summary>
    public static Task<Ecosystem> StartAsync(
        Fake version,
        IJavaRuntimeLocator javaLocator,
        string? javaTarget = null) => StartAsync(
            new FakeSource(version.Component()),
            version.Transport(),
            javaLocator,
            javaTarget);

    /// <summary>Starts a host over a substituted metadata source and transport, which is how a
    /// corrupt index or an unreachable host is put in front of the ecosystem.</summary>
    public static Task<Ecosystem> StartAsync(IMetaSource source, CannedHttp transport) =>
        StartAsync(source, transport, new FixedJavaLocator("/test/java", 17), "/test/java");

    public static Task<Ecosystem> StartAsync(IReadOnlyList<MetaComponent> components, Fake version) =>
        StartAsync(new FakeSource(components), version.Transport());

    private static async Task<Ecosystem> StartAsync(
        IMetaSource source,
        CannedHttp transport,
        IJavaRuntimeLocator? javaLocator,
        string? javaTarget)
    {
        var cache = Path.Combine(
            Path.GetTempPath(), "re.eco.minecraft.tests", Guid.NewGuid().ToString("n"));

        var client = new HttpClient(transport);
        var plugin = new MinecraftPlugin(client, source, cache, javaTarget, javaLocator);

        var host = await TestHost.CreateBuilder()
            // Trusted, because it stands in for the platform's own vocabulary plugin, which is the
            // one thing here that is not an ecosystem. The ecosystem gets Signed - exactly what the
            // composition root clamps it to, so a policy the real host would refuse is refused
            // here too.
            .AddPlugin(VocabularyPlugin.Id, new VocabularyPlugin(), TrustLevel.Trusted)
            .AddPlugin(
                MinecraftPlugin.Id,
                plugin,
                TrustLevel.Signed)
            .BuildAsync();

        return new Ecosystem(host, plugin, transport, client, cache);
    }

    /// <summary>The content address set a store sweep would protect.</summary>
    public Task<IReadOnlyCollection<string>> ReachableAsync(CancellationToken ct = default) =>
        _plugin.ReachableContentAddressesAsync(ct);

    /// <summary>Full sweeps, so a cache hit is distinguishable from a recomputation.</summary>
    public int ReachabilitySweeps => _plugin.ReachabilitySweeps;

    /// <summary>The last reachability key, for diagnosing a cache miss.</summary>
    public string? LastReachabilityKey => _plugin.LastReachabilityKey;

    /// <summary>The metadata cache directory, for diagnosing its contents.</summary>
    public string CachePath => _cache;

    /// <summary>Creates a durable descriptor in the host store.</summary>
    public Task<MinecraftInstance> CreateInstanceAsync(CreateMinecraftInstance request) =>
        _plugin.CreateInstanceAsync(request);

    /// <summary>Resolves and records a pending managed Java generation for one instance, as a
    /// selection over the network would, so a plan can read it offline.</summary>
    public async Task<Re.Eco.Minecraft.Java.ManagedJavaGeneration> PrepareManagedJavaAsync(
        string instance,
        Re.Eco.Minecraft.Java.ManagedJavaGeneration generation)
    {
        var pending = await _plugin
            .ManagedJavaRegistry(new SeededManagedJavaResolver(generation))
            .PrepareAsync(instance);
        return pending.Generation;
    }

    /// <summary>Confirms a pending managed Java generation applied, promoting it to active.</summary>
    public Task ConfirmManagedJavaAsync(string instance, long revision, string generation) =>
        _plugin
            .ManagedJavaRegistry(new SeededManagedJavaResolver(null))
            .ConfirmAppliedAsync(instance, revision, generation);

    private sealed class SeededManagedJavaResolver(
        Re.Eco.Minecraft.Java.ManagedJavaGeneration? generation)
        : Re.Eco.Minecraft.Java.IManagedJavaResolver
    {
        public Task<Re.Eco.Minecraft.Java.ManagedJavaGeneration> ResolveAsync(
            MinecraftInstance instance,
            CancellationToken ct = default) =>
            Task.FromResult(generation
                ?? throw new InvalidOperationException("No seeded managed Java generation."));
    }

    /// <summary>Requests one mod root against a seeded metadata provider and records it pending, as
    /// a network resolve would, so a plan reads the resulting generation offline.</summary>
    public async Task<Re.Eco.Minecraft.Mods.PendingModRevision> PrepareModAsync(
        string instance,
        Re.Eco.Minecraft.Mods.ModArtifact artifact)
    {
        var pending = await _plugin
            .ModRegistry([new SeededModMetadataProvider(artifact)])
            .AddAsync(instance, artifact.Provider, artifact.ProjectId);
        return pending;
    }

    /// <summary>Confirms a pending mod revision applied, promoting it to active.</summary>
    public Task ConfirmModAsync(string instance, long revision, string generation) =>
        _plugin
            .ModRegistry([])
            .ConfirmAppliedAsync(instance, revision, generation);

    private sealed class SeededModMetadataProvider(Re.Eco.Minecraft.Mods.ModArtifact artifact)
        : Re.Eco.Minecraft.Mods.IModMetadataProvider
    {
        public string Provider => artifact.Provider;

        public Task<IReadOnlyList<Re.Eco.Minecraft.Mods.ModArtifact>> GetVersionsAsync(
            string projectId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Re.Eco.Minecraft.Mods.ModArtifact>>(
                string.Equals(projectId, artifact.ProjectId, StringComparison.Ordinal)
                    ? [artifact]
                    : []);

        public Task<IReadOnlyList<Re.Eco.Minecraft.Mods.ModSearchHit>> SearchAsync(
            string query, string minecraftVersion, string loader, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<Re.Eco.Minecraft.Mods.ModSearchHit>>([]);
    }

    /// <summary>Imports one inspected pack against the plugin's active store and records it pending, as
    /// an archive import would, so a plan reads the resulting generation offline.</summary>
    public Task<Re.Eco.Minecraft.Packs.PendingPackRevision> PreparePackAsync(
        string instance,
        Re.Eco.Minecraft.Packs.InspectedPack pack,
        Re.Eco.Minecraft.Packs.PackImportOptions? options = null) =>
        _plugin.PackRegistry().ImportAsync(instance, pack, options);

    /// <summary>Confirms a pending pack revision applied, promoting it to active.</summary>
    public Task ConfirmPackAsync(string instance, long revision, string generation) =>
        _plugin.PackRegistry().ConfirmAppliedAsync(instance, revision, generation);

    /// <summary>Plans one named instance, as the kernel would.</summary>
    public Task<IReadOnlyList<PlannedStep>> PlanInstanceAsync(string instance) =>
        Planner.PlanAsync(new EntityRef(MinecraftPlugin.Kind, instance), CancellationToken.None);

    /// <summary>Plans the fixture's version, as the kernel would: a subject of this ecosystem's own
    /// kind, and an id it alone interprets.</summary>
    public Task<IReadOnlyList<PlannedStep>> PlanAsync(string version = Fake.Version) =>
        Planner.PlanAsync(new EntityRef(MinecraftPlugin.Kind, version), CancellationToken.None);

    /// <summary>Runs the fixture through ReLib's full launch pipeline into a supplied process
    /// boundary, without creating a child process.</summary>
    public Task<ProcessOutcome> LaunchAsync(
        IProcessStarter starter, string? identity = "Test_Player") => LaunchAsync(
            starter,
            new LaunchRequest(
                identity is { Length: > 0 } ? LaunchIdentity.Named(identity) : null));

    /// <summary>Describes and runs one request through the same approved description a surface would
    /// pass back after consent.</summary>
    public async Task<ProcessOutcome> LaunchAsync(
        IProcessStarter starter,
        LaunchRequest request) =>
        await LaunchInstanceAsync(Fake.Version, starter, request);

    public async Task<ProcessOutcome> LaunchInstanceAsync(
        string instance,
        IProcessStarter starter,
        LaunchRequest request)
    {
        var subject = new EntityRef(MinecraftPlugin.Kind, instance);
        var description = await Launch.DescribeAsync(subject, request, CancellationToken.None);
        return await Launch.StartAsync(
            subject,
            request,
            description,
            starter,
            CancellationToken.None);
    }

    private sealed class FixedJavaLocator(string path, int majorVersion) : IJavaRuntimeLocator
    {
        public Task<JavaRuntimeResult?> InspectAsync(
            string javaPath,
            CancellationToken ct = default) => Task.FromResult<JavaRuntimeResult?>(
                string.Equals(javaPath, path, StringComparison.Ordinal)
                    ? Runtime()
                    : null);

        public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
            Task.FromResult<JavaRuntimeResult?>(Runtime());

        public Task<JavaRuntimeResult?> FindAsync(
            JavaRequirement requirement,
            CancellationToken ct = default) => Task.FromResult<JavaRuntimeResult?>(
                requirement.MajorVersions.Count == 0
                || requirement.MajorVersions.Contains(majorVersion)
                    ? Runtime()
                    : null);

        private JavaRuntimeResult Runtime() => new()
        {
            JavaPath = path,
            Version = $"{majorVersion}.0.0",
            MajorVersion = majorVersion,
        };
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Host.DeactivateAsync();
        _client.Dispose();

        // The engine writes its metadata cache eagerly, so a test that ran leaves a directory
        // behind. That those bytes land outside every realm is recorded in docs/known-gaps.md.
        if (Directory.Exists(_cache))
            Directory.Delete(_cache, recursive: true);
    }
}
