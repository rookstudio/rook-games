using System.Net;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Mods.Modrinth;

namespace Re.Eco.Minecraft.Tests.Mods;

/// <summary>The governed metadata provider maps Modrinth's real version JSON into Eco's own
/// exact-size, digest, and dependency-closure authority, and refuses to overstate what a response
/// actually proves. The transport is faked, never the parse: each test feeds bytes shaped like
/// Modrinth's own <c>/project/{id}/version</c> body through a real <see cref="System.Net.Http.HttpClient"/>,
/// so a wrong field name or a shifted shape fails here rather than only against the live API. The
/// JSON keys are written out by hand for exactly that reason — generating them from the provider's
/// own DTOs would make the test agree with whatever the DTO happened to say.</summary>
public sealed class ModrinthMetadataProviderTests
{
    // Exactly 128 lowercase hex characters, as the planner's sha512 digest gate requires.
    private const string Sha512 =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
        + "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public async Task MapsPrimaryFileIntoAGovernedArtifactWithExactSizeAndDigest()
    {
        var json = Versions(Version(
            id: "ver-1",
            versionNumber: "2.0",
            files:
            [
                File("secondary.jar", "https://cdn.modrinth.com/secondary.jar", 5, primary: false),
                File("mod.jar", "https://cdn.modrinth.com/mod.jar", 4096, sha512: Sha512),
            ],
            dependencies: [Dependency(projectId: "lib", type: "required")]));
        var provider = Provider(json);

        var artifacts = await provider.GetVersionsAsync("root");

        var artifact = artifacts.Should().ContainSingle().Subject;
        artifact.Provider.Should().Be("modrinth");
        artifact.ProjectId.Should().Be("root");
        artifact.FileId.Should().Be("ver-1");
        artifact.Version.Should().Be("2.0");
        artifact.FileName.Should().Be("mod.jar");
        artifact.ExactSize.Should().Be(4096);
        artifact.DownloadUrl.Should().Be(new Uri("https://cdn.modrinth.com/mod.jar"));
        artifact.ProvenanceUrl.Scheme.Should().Be(Uri.UriSchemeHttps);
        artifact.Hashes["sha512"].Should().Be(Sha512);
        artifact.Compatibility.Supports("1.20.1", "fabric").Should().BeTrue();
        artifact.DependencyClosureKnown.Should().BeTrue();
        artifact.Dependencies.Should().ContainSingle()
            .Which.Should().Be(new ModDependency("modrinth", "lib", ModRelation.Required));

        // The whole point: an artifact this provider hands back must satisfy the planner's
        // authority gate untouched.
        var validate = () => ModDesiredStatePlanner.ValidateArtifact(artifact);
        validate.Should().NotThrow();
    }

    [Fact]
    public async Task RequestsTheProjectVersionEndpointForTheGivenProject()
    {
        var handler = new CapturingHandler(Versions());
        var provider = new ModrinthMetadataProvider(new RecordingSearch(), new HttpClient(handler));

        await provider.GetVersionsAsync("sodium");

        handler.LastUrl.Should().Be("https://api.modrinth.com/v2/project/sodium/version");
    }

    [Fact]
    public async Task IncompatibleAndOptionalRelationsMapWhileEmbeddedIsOptional()
    {
        var provider = Provider(Versions(Version(
            id: "ver-1",
            dependencies:
            [
                Dependency(projectId: "conflicting", type: "incompatible"),
                Dependency(projectId: "nice-to-have", type: "optional"),
                Dependency(projectId: "bundled", type: "embedded"),
            ])));

        var artifact = (await provider.GetVersionsAsync("root")).Single();

        artifact.DependencyClosureKnown.Should().BeTrue();
        artifact.Dependencies.Should().BeEquivalentTo(new[]
        {
            new ModDependency("modrinth", "conflicting", ModRelation.Conflicts),
            new ModDependency("modrinth", "nice-to-have", ModRelation.Optional),
            new ModDependency("modrinth", "bundled", ModRelation.Optional),
        });
    }

    [Fact]
    public async Task AnUnknownRelationMakesTheClosureUnprovable()
    {
        var provider = Provider(Versions(Version(
            id: "ver-1",
            dependencies: [Dependency(projectId: "mystery", type: "someday-maybe")])));

        var artifact = (await provider.GetVersionsAsync("root")).Single();

        artifact.DependencyClosureKnown.Should().BeFalse();
        var validate = () => ModDesiredStatePlanner.ValidateArtifact(artifact);
        validate.Should().Throw<ModAuthorityException>().WithMessage("*dependency closure*");
    }

    [Fact]
    public async Task ARequiredDependencyWithoutAProjectIdMakesTheClosureUnprovable()
    {
        var provider = Provider(Versions(Version(
            id: "ver-1",
            dependencies: [Dependency(projectId: null, type: "required")])));

        var artifact = (await provider.GetVersionsAsync("root")).Single();

        artifact.DependencyClosureKnown.Should().BeFalse();
    }

    [Fact]
    public async Task AnOptionalDependencyWithoutAProjectIdIsDroppedButKeepsTheClosureKnown()
    {
        var provider = Provider(Versions(Version(
            id: "ver-1",
            dependencies: [Dependency(projectId: null, type: "optional")])));

        var artifact = (await provider.GetVersionsAsync("root")).Single();

        artifact.DependencyClosureKnown.Should().BeTrue();
        artifact.Dependencies.Should().BeEmpty();
    }

    [Fact]
    public async Task AVersionWithoutFilesIsSkippedRatherThanTurnedIntoAnUnprovablePin()
    {
        var provider = Provider(Versions(
            Version(id: "empty", files: []),
            Version(id: "ok")));

        var artifacts = await provider.GetVersionsAsync("root");

        artifacts.Should().ContainSingle().Which.FileId.Should().Be("ok");
    }

    [Fact]
    public async Task NewerPublicationOutranksOlderSoThePlannerPicksTheLatest()
    {
        var provider = Provider(Versions(
            Version(id: "old", published: "2020-01-01T00:00:00Z"),
            Version(id: "new", published: "2024-01-01T00:00:00Z")));

        var artifacts = await provider.GetVersionsAsync("root");

        artifacts.OrderByDescending(artifact => artifact.Rank).First().FileId.Should().Be("new");
    }

    [Fact]
    public async Task VersionDisplayNameAndCanonicalProjectPageAreCaptured()
    {
        var provider = Provider(Versions(Version(id: "ver-1", name: "Sodium 0.5.11")));

        var artifact = (await provider.GetVersionsAsync("root")).Single();

        artifact.DisplayName.Should().Be("Sodium 0.5.11");
        artifact.ProjectUrl.Should().Be(new Uri("https://modrinth.com/project/root"));
        artifact.Author.Should().BeNull();
        artifact.Downloads.Should().BeNull();
    }

    [Fact]
    public async Task SearchIsDelegatedToTheNeutralDiscoverySeam()
    {
        var search = new RecordingSearch();
        var provider = new ModrinthMetadataProvider(search, new HttpClient(new CapturingHandler("[]")));

        var results = await provider.SearchAsync("perf", "1.20.1", "fabric");

        results.Should().ContainSingle().Which.ProjectId.Should().Be("hit");
        search.Calls.Should().ContainSingle().Which.Should().Be(("perf", "1.20.1", "fabric"));
    }

    private static ModrinthMetadataProvider Provider(string versionsJson) =>
        new(new RecordingSearch(), new HttpClient(new CapturingHandler(versionsJson)));

    // ── Hand-authored Modrinth-shaped JSON (keys deliberately literal) ──────────

    private static string Versions(params string[] versions) =>
        "[" + string.Join(",", versions) + "]";

    private static string Version(
        string id,
        string versionNumber = "1.0",
        string[]? files = null,
        string[]? dependencies = null,
        string published = "2021-01-01T00:00:00Z",
        string? name = null)
    {
        var nameField = name is null ? "" : $"\"name\": \"{name}\",";
        return $$"""
        {
          "id": "{{id}}",
          "project_id": "canonical-{{id}}",
          {{nameField}}
          "version_number": "{{versionNumber}}",
          "game_versions": ["1.20.1"],
          "loaders": ["fabric"],
          "date_published": "{{published}}",
          "files": [{{string.Join(",", files ?? [File("mod.jar", "https://cdn.modrinth.com/mod.jar", 12, sha512: Sha512)])}}],
          "dependencies": [{{string.Join(",", dependencies ?? [])}}]
        }
        """;
    }

    private static string File(
        string filename,
        string url,
        long size,
        bool primary = true,
        string? sha512 = null)
    {
        var hashes = sha512 is null ? "{}" : $$"""{ "sha512": "{{sha512}}" }""";
        return $$"""
        {
          "url": "{{url}}",
          "filename": "{{filename}}",
          "primary": {{(primary ? "true" : "false")}},
          "size": {{size}},
          "hashes": {{hashes}}
        }
        """;
    }

    private static string Dependency(string? projectId, string type)
    {
        var project = projectId is null ? "null" : $"\"{projectId}\"";
        return $$"""
        {
          "project_id": {{project}},
          "version_id": null,
          "dependency_type": "{{type}}"
        }
        """;
    }

    private sealed class CapturingHandler(string json) : HttpMessageHandler
    {
        public string? LastUrl { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri!.ToString();
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            return Task.FromResult(response);
        }
    }

    private sealed class RecordingSearch : IModSearchProvider
    {
        public List<(string Query, string Minecraft, string Loader)> Calls { get; } = [];

        public string Provider => "modrinth";

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query,
            string minecraftVersion,
            string loader,
            CancellationToken ct = default)
        {
            Calls.Add((query, minecraftVersion, loader));
            return Task.FromResult<IReadOnlyList<ModSearchHit>>(
                [new("modrinth", "hit", "Hit")]);
        }
    }
}
