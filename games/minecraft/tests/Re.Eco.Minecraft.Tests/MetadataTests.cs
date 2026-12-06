using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;
using ReLib.Meta.Sources.Upstream.Mojang;
using ReLib.Meta.Sources.Upstream.Mojang.Client;

namespace Re.Eco.Minecraft.Tests;

/// <summary>Reading somebody else's published manifests, which is the one part of this ecosystem
/// that has to keep up with a format it does not own. Two properties are pinned here: that every
/// byte a plan is derived from was checked against the digest the publisher published for it, and
/// that a manifest this ecosystem cannot map is refused next to the missing field rather than
/// mapped onto a default that surfaces later as a game which will not start.
///
/// <para>It also speaks for Minecraft and nothing else, which is what lets a loader's source be
/// chained beside it later without either one having to lie about its coverage.</para></summary>
public sealed class MetadataTests
{
    private const string VersionUrl = Layout.MetaHost + "v1/packages/deadbeef/1.20.1.json";
    private const string Version = "1.20.1";

    /// <summary>A version JSON with everything the planner reads and nothing it does not.</summary>
    private const string Complete = """
        {
          "id": "1.20.1",
          "type": "release",
          "mainClass": "net.minecraft.client.main.Main",
          "javaVersion": { "component": "java-runtime-gamma", "majorVersion": 17 },
          "downloads": {
            "client": {
              "url": "https://piston-data.mojang.com/v1/objects/abc/client.jar",
              "sha1": "c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1",
              "size": 24
            }
          },
          "assetIndex": {
            "id": "5",
            "sha1": "a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5a5",
            "url": "https://piston-meta.mojang.com/v1/packages/a5/5.json",
            "size": 400,
            "totalSize": 700
          },
          "arguments": {
            "game": ["--username", { "value": "--demo", "rules": [{ "action": "allow" }] }],
            "jvm": [{ "value": ["-Xss1M", "-Dfoo=bar"] }]
          },
          "libraries": [
            {
              "name": "com.example:resolved:1.0",
              "downloads": {
                "artifact": {
                  "url": "https://libraries.minecraft.net/com/example/resolved-1.0.jar",
                  "sha1": "a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1a1",
                  "size": 4
                },
                "classifiers": {
                  "natives-linux": {
                    "url": "https://libraries.minecraft.net/com/example/resolved/1.0/n.jar",
                    "sha1": "e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4e4",
                    "size": 7
                  }
                }
              },
              "natives": { "linux": "natives-linux" },
              "rules": [{ "action": "allow", "os": { "name": "linux" } }],
              "extract": { "exclude": ["META-INF/"] }
            },
            {
              "name": "com.example:coordinate:2.0",
              "url": "https://maven.example.com/"
            }
          ]
        }
        """;

    [Fact]
    public async Task ASourceForMinecraftAnswersNothingAboutAnotherEcosystem()
    {
        var transport = Serving(Complete);
        var source = Source(transport);

        var answer = await source.GetComponentAsync("net.fabricmc.fabric-loader", "0.15.11");

        // Null, not a guess: a Fabric source is a different source, and a manifest read on its
        // behalf would be this ecosystem claiming coverage it does not have.
        answer.Should().BeNull();
        transport.Requested.Should().BeEmpty();
    }

    [Fact]
    public async Task AVersionTheManifestDoesNotListIsNotInvented()
    {
        var source = Source(Serving(Complete));

        var answer = await source.GetComponentAsync(WellKnownUids.Minecraft, "1.21.4");

        answer.Should().BeNull();
    }

    [Fact]
    public async Task TheIndexIsEveryVersionTheManifestPublishesAndItsChannel()
    {
        var source = Source(Serving(Complete));

        var index = await source.GetIndexAsync();

        index.Should().HaveCount(1);
        index[0].Uid.Should().Be(WellKnownUids.Minecraft);
        index[0].Version.Should().Be(Version);
        index[0].Kind.Should().Be(ComponentKind.Game);

        // "release" is a channel Mojang publishes; "recommended" is a word it does not, so the two
        // are only ever the same claim for a release.
        index[0].Recommended.Should().BeTrue();
    }

    [Fact]
    public async Task ASnapshotIsOfferedAndNeverRecommended()
    {
        var source = Source(Serving(Complete, type: "snapshot"));

        var index = await source.GetIndexAsync();

        index[0].Recommended.Should().BeFalse();
    }

    [Fact]
    public async Task TheMappingCarriesEverythingAPlanIsDerivedFrom()
    {
        var source = Source(Serving(Complete));

        var component = await source.GetComponentAsync(WellKnownUids.Minecraft, Version);

        component.Should().NotBeNull();
        component!.Uid.Should().Be(WellKnownUids.Minecraft);
        component.Version.Should().Be(Version);

        // Vanilla merges first and anything else overrides it, which is what a negative order means
        // to the engine; a loader arriving later has to be able to win.
        component.Order.Should().Be(-2);
        component.MainJarSha1.Should().Be("c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1c1");
        component.MainJarSize.Should().Be(24);
        component.AssetIndex!.Id.Should().Be("5");
        component.AssetIndex.Size.Should().Be(400);
        component.AssetIndex.TotalSize.Should().Be(700);
        component.JavaRequirement!.MajorVersions.Should().Equal([17]);
        component.Fragment!.MainClass.Should().Be("net.minecraft.client.main.Main");
        component.Fragment.GameArguments.Should().HaveCount(2);
        component.Fragment.JvmArguments.Should().ContainSingle()
            .Which.Values.Should().Equal(["-Xss1M", "-Dfoo=bar"]);
    }

    [Fact]
    public async Task ALibraryKeepsItsRulesAndNativesForTheEngineToEvaluate()
    {
        var source = Source(Serving(Complete));

        var component = await source.GetComponentAsync(WellKnownUids.Minecraft, Version);
        var library = component!.Fragment!.Libraries[0];

        // The rules travel with the entry: which platform they include is the engine's decision,
        // evaluated once for this machine, and mapping them away here would decide it too early.
        library.Rules.Should().ContainSingle().Which.OsName.Should().Be("linux");
        library.Natives!.Natives.Should().ContainKey("linux");
        library.Size.Should().Be(4);
        library.Classifiers.Should().NotBeNull();
        library.Classifiers!.Should().ContainKey("natives-linux");
        library.Classifiers!["natives-linux"].Size.Should().Be(7);
        library.ExtractExcludes.Should().Equal(["META-INF/"]);
        library.MavenBaseUrl.Should().BeNull("a resolved url is the one answer to where it is");
    }

    [Fact]
    public async Task ALibraryPublishedAsACoordinateKeepsItsRepository()
    {
        var source = Source(Serving(Complete));

        var component = await source.GetComponentAsync(WellKnownUids.Minecraft, Version);
        var library = component!.Fragment!.Libraries[1];

        library.Url.Should().BeNull();
        library.MavenBaseUrl.Should().Be("https://maven.example.com/");
    }

    [Fact]
    public async Task AnOmittedArtifactSizeRemainsMissingRatherThanBecomingZero()
    {
        var withoutSize = Complete.Replace(
            "\"size\": 24", "\"publisherOmittedSize\": true", StringComparison.Ordinal);
        var source = Source(Serving(withoutSize));

        var component = await source.GetComponentAsync(WellKnownUids.Minecraft, Version);

        component!.MainJarSize.Should().BeNull(
            "zero is a valid exact size, while an omitted size cannot bound a fetch");
    }

    [Fact]
    public async Task MetadataLargerThanThePolicyCeilingIsRefusedBeforeParsing()
    {
        var oversized = new byte[MojangUpstreamSource.MaxMetadataBytes + 1];
        var transport = new CannedHttp().Serve(MojangUpstreamSource.ManifestUrl, oversized);

        var refusal = await Assert.ThrowsAsync<MalformedResponseException>(
            () => Source(transport).GetIndexAsync());

        refusal.Message.Should().Contain("metadata ceiling");
    }

    [Fact]
    public async Task AVersionJsonThatDoesNotHashToItsPublishedDigestIsRefused()
    {
        var wrong = new string('0', 40);
        var source = Source(Serving(Complete, sha1: wrong));

        var refusal = await Assert.ThrowsAsync<MalformedResponseException>(
            () => source.GetComponentAsync(WellKnownUids.Minecraft, Version));

        // Not one of these bytes ever reaches the world, and they are still verified: metadata is
        // the input every promise in the plan is derived from.
        refusal.Message.Should().Contain("hashed to").And.Contain(wrong);
    }

    [Fact]
    public async Task AManifestListingNoAddressableVersionIsRefused()
    {
        var transport = new CannedHttp().Serve(
            MojangUpstreamSource.ManifestUrl, Encoding.UTF8.GetBytes("""{"versions":[]}"""));

        await Assert.ThrowsAsync<MalformedResponseException>(
            () => Source(transport).GetIndexAsync());
    }

    [Fact]
    public async Task ManifestBytesThatAreNotTheShapeExpectedAreRefused()
    {
        var transport = new CannedHttp().Serve(
            MojangUpstreamSource.ManifestUrl, Encoding.UTF8.GetBytes("not json at all"));

        var refusal = await Assert.ThrowsAsync<MalformedResponseException>(
            () => Source(transport).GetIndexAsync());

        refusal.Message.Should().Contain("not the shape expected");
    }

    [Theory]
    [InlineData("""{ "id": "1.20.1" }""", "mainClass")]
    [InlineData(
        """{ "id": "1.20.1", "mainClass": "M", "libraries": [ { "url": "https://x/" } ] }""",
        "Maven coordinate")]
    [InlineData(
        """{ "id": "1.20.1", "mainClass": "M", "libraries": [ { "name": "a:b:1", """
        + """ "rules": [ { "os": { "name": "linux" } } ] } ] }""",
        "no action")]
    public async Task AVersionThisEcosystemCannotMapIsRefusedNextToTheMissingField(
        string json, string named)
    {
        var source = Source(Serving(json));

        var refusal = await Assert.ThrowsAsync<MalformedResponseException>(
            () => source.GetComponentAsync(WellKnownUids.Minecraft, Version));

        // Named, because each of these is a fact about that publisher's manifest, and a refusal
        // that does not say which field leaves nobody able to act on it.
        refusal.Message.Should().Contain(named);
    }

    [Fact]
    public async Task AHostThatDoesNotAnswerIsReportedAsUnavailableRatherThanEmpty()
    {
        var refusal = await Assert.ThrowsAsync<MetaSourceUnavailableException>(
            () => Source(new CannedHttp()).GetIndexAsync());

        // Unavailable is a different fact from malformed: the engine's cache serves a stale copy on
        // the first and must not on the second.
        refusal.Message.Should().Contain("404");
    }

    [Fact]
    public async Task AVersionPublishedOutsideEveryDeclaredHostIsNotRead()
    {
        var version = Encoding.UTF8.GetBytes(Complete);
        var elsewhere = "https://cdn.example.invalid/1.20.1.json";
        var transport = new CannedHttp()
            .Serve(MojangUpstreamSource.ManifestUrl, Manifest(elsewhere, Sha1Of(version), "release"))
            .Serve(elsewhere, version);

        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Source(transport).GetComponentAsync(WellKnownUids.Minecraft, Version));

        // This read happens before any plan exists, so no capability could have been issued for it
        // and no broker will refuse it. Confining it to the declared hosts is this line.
        refusal.Message.Should().Contain("cdn.example.invalid");
        transport.Requested.Should().NotContain(elsewhere);
    }

    private static MojangUpstreamSource Source(CannedHttp transport) =>
        new(new PistonMetaClient(new HttpClient(transport), Layout.Declared));

    /// <summary>A transport publishing one version, with the manifest's digest for it computed
    /// from the bytes actually served unless a test says otherwise.</summary>
    private static CannedHttp Serving(string versionJson, string? sha1 = null, string? type = null)
    {
        var version = Encoding.UTF8.GetBytes(versionJson);

        return new CannedHttp()
            .Serve(
                MojangUpstreamSource.ManifestUrl,
                Manifest(VersionUrl, sha1 ?? Sha1Of(version), type ?? "release"))
            .Serve(VersionUrl, version);
    }

    private static byte[] Manifest(string url, string sha1, string type) => Encoding.UTF8.GetBytes(
        $$"""
        {
          "latest": { "release": "{{Version}}" },
          "versions": [
            {
              "id": "{{Version}}",
              "type": "{{type}}",
              "url": "{{url}}",
              "sha1": "{{sha1}}",
              "releaseTime": "2023-06-12T13:25:51+00:00"
            }
          ]
        }
        """);

    private static string Sha1Of(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData(bytes));
}
