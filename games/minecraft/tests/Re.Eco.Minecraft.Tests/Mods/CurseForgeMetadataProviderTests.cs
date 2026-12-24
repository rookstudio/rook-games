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

    [Fact]
    public async Task ProjectResponseEnrichesInstalledArtifactWithoutAnExtraRequest()
    {
        const string project =
            """
            {"data":{"id":9,"name":"Just Enough Items","slug":"jei",
            "summary":"Recipe browser","classId":6,"downloadCount":123456,
            "links":{"websiteUrl":"https://www.curseforge.com/minecraft/mc-mods/jei"},
            "authors":[{"name":"mezz"}]}}
            """;
        var handler = new CannedHandler(Files(File(
            id: 500, modId: 9, name: "JEI 15.2", fileName: "jei.jar",
            downloadUrl: "https://edge.forgecdn.net/files/500/1/jei.jar")), project);
        var provider = new CurseForgeMetadataProvider("test-key", new HttpClient(handler));

        var artifact = (await provider.GetVersionsAsync("9")).Should().ContainSingle().Subject;

        artifact.Title.Should().Be("Just Enough Items");
        artifact.DisplayName.Should().Be("JEI 15.2");
        artifact.Author.Should().Be("mezz");
        artifact.Downloads.Should().Be(123456);
        artifact.Description.Should().Be("Recipe browser");
        artifact.ProjectUrl.Should()
            .Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/jei"));
        handler.Requests.Should().Be(
            2, "the files page and the project response the API already returns for the list");
    }

    [Fact]
    public async Task UnrelatedProjectWebsiteUrlIsRejectedInFavourOfTheOfficialSlugPage()
    {
        const string project =
            """
            {"data":{"id":9,"name":"Project","slug":"project","summary":"",
            "classId":6,"links":{"websiteUrl":"https://evil.example/minecraft/mc-mods/project"}}}
            """;
        var handler = new CannedHandler(Files(File(
            id: 1, modId: 9, name: "m", fileName: "m.jar",
            downloadUrl: "https://edge.forgecdn.net/files/1/0/m.jar")), project);
        var provider = new CurseForgeMetadataProvider("test-key", new HttpClient(handler));

        var artifact = (await provider.GetVersionsAsync("9")).Single();

        artifact.ProjectUrl.Should()
            .Be(new Uri("https://www.curseforge.com/minecraft/mc-mods/project"));
    }

    private static CurseForgeMetadataProvider Provider(string filesJson) =>
        new("test-key", new HttpClient(new CannedHandler(filesJson)));

    private const string DefaultProjectJson =
        """{"data":{"id":9,"name":"Project","slug":"project","summary":"","classId":6}}""";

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

    private sealed class CannedHandler(
        string filesJson,
        string projectJson = CurseForgeMetadataProviderTests.DefaultProjectJson) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = request.RequestUri?.AbsolutePath ?? "";
            var json = path.EndsWith("/files", StringComparison.Ordinal)
                ? filesJson
                : projectJson;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }
}
