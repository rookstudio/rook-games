using System.Net;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Mods.CurseForge;

namespace Re.Eco.Minecraft.Tests.Mods;

/// <summary>The CurseForge governed provider maps CurseForge's real files JSON into Eco's own
/// exact-size, digest, and dependency-closure authority, and refuses what a response cannot prove.
/// The transport is faked, never the parse: each test feeds bytes shaped like CurseForge's own
/// <c>mods/{id}/files</c> body through a real <see cref="HttpClient"/>, so a wrong field name fails
/// here rather than only against the live API. The key is sent as a header, so a download URL the
/// planner accepts must be credential-free on its own.</summary>
public sealed class CurseForgeMetadataProviderTests
{
    // 64 lowercase hex characters: a SHA-256 as CurseForge publishes it under algo 2.
    private const string Sha256 =
        "89abcdef0123456789abcdef0123456789abcdef0123456789abcdef01234567";

    [Fact]
    public async Task MapsAFileIntoAGovernedArtifactSplittingLoadersFromGameVersions()
    {
        var provider = Provider(Files(File(
            id: 500, modId: 238222, name: "JEI 15.2", fileName: "jei.jar",
            downloadUrl: "https://edge.forgecdn.net/files/500/1/jei.jar",
            gameVersions: ["1.20.1", "Fabric"],
            dependencies: [Dependency(modId: 111, relationType: 3)])));

        var artifact = (await provider.GetVersionsAsync("238222")).Should().ContainSingle().Subject;

        artifact.Provider.Should().Be("curseforge");
        artifact.ProjectId.Should().Be("238222");
        artifact.FileId.Should().Be("500");
        artifact.FileName.Should().Be("jei.jar");
        artifact.DownloadUrl.Should().Be(new Uri("https://edge.forgecdn.net/files/500/1/jei.jar"));
        artifact.ProvenanceUrl.Scheme.Should().Be(Uri.UriSchemeHttps);
        artifact.Hashes["sha256"].Should().Be(Sha256);
        artifact.Compatibility.Supports("1.20.1", "fabric").Should().BeTrue();
        artifact.Compatibility.MinecraftVersions.Should().Equal("1.20.1");
        artifact.Dependencies.Should().ContainSingle()
            .Which.Should().Be(new ModDependency("curseforge", "111", ModRelation.Required));
        artifact.DependencyClosureKnown.Should().BeTrue();

        var validate = () => ModDesiredStatePlanner.ValidateArtifact(artifact);
        validate.Should().NotThrow();
    }

    [Fact]
    public async Task AFileWithoutAGovernedDownloadUrlIsSkipped()
    {
        var provider = Provider(Files(
            File(id: 1, modId: 9, name: "blocked", fileName: "x.jar", downloadUrl: null),
            File(id: 2, modId: 9, name: "ok", fileName: "y.jar",
                downloadUrl: "https://edge.forgecdn.net/files/2/0/y.jar")));

        var artifacts = await provider.GetVersionsAsync("9");

        artifacts.Should().ContainSingle().Which.FileId.Should().Be("2");
    }

    [Fact]
    public async Task AnUnknownRelationTypeMakesTheClosureUnprovable()
    {
        var provider = Provider(Files(File(
            id: 1, modId: 9, name: "m", fileName: "m.jar",
            downloadUrl: "https://edge.forgecdn.net/files/1/0/m.jar",
            dependencies: [Dependency(modId: 5, relationType: 99)])));

        var artifact = (await provider.GetVersionsAsync("9")).Single();

        artifact.DependencyClosureKnown.Should().BeFalse();
        var validate = () => ModDesiredStatePlanner.ValidateArtifact(artifact);
        validate.Should().Throw<ModAuthorityException>();
    }

    [Fact]
    public async Task ANonNumericProjectIdIsRefusedBecauseTheApiAddressesModsByNumber()
    {
        var provider = Provider(Files());

        var act = () => provider.GetVersionsAsync("sodium");

        await act.Should().ThrowAsync<ModResolutionException>();
    }

    private static CurseForgeMetadataProvider Provider(string filesJson) =>
        new("test-key", new HttpClient(new CannedHandler(filesJson)));

    private static string Files(params string[] files) =>
        $$"""{ "data": [{{string.Join(",", files)}}] }""";

    private static string File(
        int id,
        int modId,
        string name,
        string fileName,
        string? downloadUrl,
        string[]? gameVersions = null,
        string[]? dependencies = null)
    {
        var url = downloadUrl is null ? "null" : $"\"{downloadUrl}\"";
        var versions = gameVersions ?? ["1.20.1", "Fabric"];
        return $$"""
        {
          "id": {{id}},
          "modId": {{modId}},
          "displayName": "{{name}}",
          "fileName": "{{fileName}}",
          "fileDate": "2024-01-01T00:00:00Z",
          "fileLength": 4096,
          "downloadUrl": {{url}},
          "gameVersions": [{{string.Join(",", versions.Select(v => $"\"{v}\""))}}],
          "hashes": [{ "value": "{{Sha256}}", "algo": 2 }],
          "dependencies": [{{string.Join(",", dependencies ?? [])}}]
        }
        """;
    }

    private static string Dependency(int modId, int relationType) =>
        $$"""{ "modId": {{modId}}, "relationType": {{relationType}} }""";

    private sealed class CannedHandler(string filesJson) : HttpMessageHandler
    {
        private const string ProjectJson =
            """{"data":{"id":9,"name":"Project","slug":"project","summary":"","classId":6}}""";

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            var json = path.EndsWith("/files", StringComparison.Ordinal)
                ? filesJson
                : ProjectJson;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
