using System.Net;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests.Catalog;

public sealed class HytaleCatalogClientTests
{
    [Fact]
    public async Task ModifoldSearchParsesProjectsAndPagination()
    {
        var handler = new FakeHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/projects");
            var query = request.RequestUri.Query;
            query.Should().Contain("project_type=mod").And.Contain("search=voice");
            return CatalogFixtures.Json($$"""
            {
              "projects": [{{CatalogFixtures.Project(
                  "alpha",
                  "Alpha",
                  CatalogFixtures.File("f1", "1.0.0", "alpha.jar", 10))}}],
              "pagination": {"current_page": 2, "total_pages": 3}
            }
            """);
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http);

        var page = await client.SearchAsync(new HytaleCatalogQuery(
            HytaleCatalogSources.Modifold, "voice", Page: 2, Limit: 10));

        page.Page.Should().Be(2);
        page.HasMore.Should().BeTrue();
        page.Projects.Should().ContainSingle();
        var project = page.Projects[0];
        project.Key.Should().Be("modifold:alpha");
        project.Title.Should().Be("Alpha");
        project.Owner.Should().Be("maker");
        project.Files.Should().ContainSingle().Which.Id.Should().Be("f1");
    }

    [Fact]
    public async Task ModifoldProjectKeepsDependencyKinds()
    {
        var handler = new FakeHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/projects/alpha");
            return CatalogFixtures.Json(CatalogFixtures.Project(
                "alpha",
                "Alpha",
                CatalogFixtures.File(
                    "f1",
                    "1.0.0",
                    "alpha.jar",
                    10,
                    dependencies: "["
                        + CatalogFixtures.Dependency("beta")
                        + ","
                        + CatalogFixtures.Dependency("gamma", "optional")
                        + ","
                        + CatalogFixtures.Dependency("delta", "incompatible")
                        + ","
                        + CatalogFixtures.Dependency("epsilon", "embedded")
                        + "]")));
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http);

        var project = await client.GetProjectAsync("modifold", "alpha");

        project.Files.Should().ContainSingle();
        project.Files[0].Dependencies.Select(dependency => dependency.Kind).Should().Equal(
            HytaleDependencyKind.Required,
            HytaleDependencyKind.Optional,
            HytaleDependencyKind.Incompatible,
            HytaleDependencyKind.Embedded);
    }

    [Fact]
    public async Task CurseForgeWithoutKeyFailsBeforeNetworkAndNamesTheSetting()
    {
        var handler = new FakeHandler(_ => CatalogFixtures.Missing());
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http);

        var action = () => client.SearchAsync(new HytaleCatalogQuery(
            HytaleCatalogSources.CurseForge, "voice"));

        var exception = await action.Should().ThrowAsync<HytaleException>();
        exception.Which.Message.Should().Contain("RL_HYTALE_CURSEFORGE_KEY");
        handler.Calls.Should().Be(0);
    }

    [Fact]
    public async Task CurseForgeGuestModeLetsHostInjectTheKeyAndMapsAuthenticationFailure()
    {
        var handler = new FakeHandler(request =>
        {
            request.Headers.Contains("x-api-key").Should().BeFalse(
                "the guest must never send a secret header of its own");
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"error\":\"unauthorized\"}"),
            };
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http, curseForgeHostAuth: true);

        var action = () => client.SearchAsync(new HytaleCatalogQuery(
            HytaleCatalogSources.CurseForge, "voice"));

        var exception = await action.Should().ThrowAsync<HytaleCatalogException>();
        exception.Which.Message.Should().Contain("host credential grant");
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task CurseForgeSearchSendsTheKeyAndMapsPagination()
    {
        var handler = new FakeHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/mods/search");
            request.RequestUri.Query.Should().Contain("gameId=70216");
            return CatalogFixtures.Json("""
            {
              "data": [{
                "id": 42,
                "slug": "voice",
                "name": "Voice",
                "summary": "Talks",
                "logo": {"url": "https://media.forgecdn.net/42.png"},
                "downloadCount": 99,
                "dateModified": "2026-03-01T00:00:00Z",
                "categories": [{"name": "Utility"}],
                "gameVersions": ["0.7.3"],
                "authors": [{"name": "maker"}],
                "screenshots": [{"url": "https://media.forgecdn.net/42-1.png"}]
              }],
              "pagination": {"index": 0, "pageSize": 20, "resultCount": 1, "totalCount": 5}
            }
            """);
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http, "secret");

        var page = await client.SearchAsync(new HytaleCatalogQuery(
            HytaleCatalogSources.CurseForge, "voice"));

        page.HasMore.Should().BeTrue();
        page.Projects.Should().ContainSingle();
        page.Projects[0].Source.Should().Be("curseforge");
        page.Projects[0].Key.Should().Be("curseforge:42");
        page.Projects[0].Owner.Should().Be("maker");
        handler.Keys.Should().ContainSingle().Which.Should().Be("secret");
    }

    [Fact]
    public async Task CurseForgeFilesMapHashAndFallbackDownloadUrl()
    {
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v1/mods/42")
            {
                return CatalogFixtures.Json("""
                {
                  "data": {
                    "id": 42,
                    "slug": "voice",
                    "name": "Voice",
                    "summary": "Talks",
                    "downloadCount": 1,
                    "gameVersions": ["0.7.3"]
                  }
                }
                """);
            }

            request.RequestUri.AbsolutePath.Should().Be("/v1/mods/42/files");
            return CatalogFixtures.Json("""
            {
              "data": [{
                "id": 1234567,
                "displayName": "Voice 1.0",
                "fileName": "voice.jar",
                "fileLength": 512,
                "fileDate": "2026-03-01T00:00:00Z",
                "releaseType": 1,
                "downloadCount": 3,
                "gameVersions": ["0.7.3"],
                "downloadUrl": null,
                "hashes": [{"algo": 1, "value": "ABCDEF"}, {"algo": 2, "value": "DEADBEEF"}],
                "dependencies": [{"modId": 7, "relationType": 3}]
              }],
              "pagination": {"index": 0, "pageSize": 50, "resultCount": 1, "totalCount": 1}
            }
            """);
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http, "secret");

        var project = await client.GetProjectAsync("curseforge", "42");

        project.Files.Should().ContainSingle();
        var file = project.Files[0];
        file.Sha1.Should().Be("abcdef");
        file.Sha256.Should().BeNull();
        file.DownloadUrl.Should().Be("https://edge.forgecdn.net/files/1234/567/voice.jar");
        file.Dependencies.Should().ContainSingle().Which.Kind.Should()
            .Be(HytaleDependencyKind.Required);
    }

    [Fact]
    public async Task CurseForgeSlugResolvesThroughAnExactSearch()
    {
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/mods/search")
            {
                return CatalogFixtures.Json("""
                {
                  "data": [{
                    "id": 42,
                    "slug": "voice",
                    "name": "Voice",
                    "summary": "Talks",
                    "downloadCount": 1,
                    "gameVersions": ["0.7.3"]
                  }]
                }
                """);
            }

            if (path == "/v1/mods/42")
            {
                return CatalogFixtures.Json("""
                {
                  "data": {
                    "id": 42,
                    "slug": "voice",
                    "name": "Voice",
                    "summary": "Talks",
                    "downloadCount": 1,
                    "gameVersions": ["0.7.3"]
                  }
                }
                """);
            }

            path.Should().Be("/v1/mods/42/files");
            return CatalogFixtures.Json("""
            {
              "data": [{
                "id": 1234567,
                "displayName": "Voice 1.0",
                "fileName": "voice.jar",
                "fileLength": 10,
                "fileDate": "2026-03-01T00:00:00Z",
                "releaseType": 1,
                "gameVersions": ["0.7.3"],
                "downloadUrl": "https://edge.forgecdn.net/files/1234/567/voice.jar"
              }]
            }
            """);
        });
        using var http = new HttpClient(handler);
        var client = new HytaleCatalogClient(http, "secret");

        var project = await client.GetProjectAsync("curseforge", "voice");

        project.Id.Should().Be("42");
        project.Slug.Should().Be("voice");
        project.Files.Should().ContainSingle().Which.FileName.Should().Be("voice.jar");
    }
}
