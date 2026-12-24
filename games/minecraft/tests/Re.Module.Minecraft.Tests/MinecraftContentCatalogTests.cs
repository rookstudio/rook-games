using System.Net;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Minecraft's content profile names the catalogs each category can browse and reports
/// one unavailable rather than offering a search that cannot run; catalog search honors the chosen
/// source, page and instance compatibility, and installed pack entries never enter the mod apply
/// path.</summary>
public sealed class MinecraftContentCatalogTests
{
    private const string CurseForgeKey = "RELIB_CURSEFORGE_API_KEY";

    [Fact]
    public async Task ProfileExposesModAndPackCategoriesAndSafeMissingKeyBehavior()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        var content = await ContentAsync(fixture);

        var profile = await ProfileAsync(content, instanceId);

        profile.Categories.Select(category => (category.Kind, category.Title)).Should().Equal(
            (ContentKinds.Mod, "Mods"),
            (ContentKinds.ResourcePack, "Resource packs"),
            (ContentKinds.ShaderPack, "Shaders"));

        var mods = profile.Categories.Single(category => category.Kind == ContentKinds.Mod);
        mods.Catalogs.Select(catalog => (catalog.Id, catalog.Title)).Should().Equal(
            ("modrinth", "Modrinth"),
            ("curseforge", "CurseForge"));
        mods.Catalogs.Single(catalog => catalog.Id == "modrinth")
            .UnavailableReason.Should().BeNull();
        mods.Catalogs.Single(catalog => catalog.Id == "curseforge")
            .UnavailableReason.Should().Contain("RELIB_CURSEFORGE_API_KEY");

        profile.Categories.Single(category => category.Kind == ContentKinds.ResourcePack)
            .Catalogs.Should().BeEmpty();
        profile.Categories.Single(category => category.Kind == ContentKinds.ShaderPack)
            .Catalogs.Should().BeEmpty();

        var searched = await content.SearchAsync(new ContentQuery(
            instanceId, "sodium", ContentKinds.Mod, 25)
        {
            Source = "curseforge",
            Page = 2,
        });
        searched.Should().BeEmpty();
        fixture.Http.Requests.Should().BeEmpty(
            "a catalog listed as unavailable must never make an unauthenticated request");
    }

    [Fact]
    public async Task VanillaExplainsWhyModSearchIsUnavailable()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Plain");
        var profile = await ProfileAsync(await ContentAsync(fixture), instanceId);
        profile.Categories.Single(category => category.Kind == ContentKinds.Mod)
            .Catalogs.Single(catalog => catalog.Id == "modrinth")
            .UnavailableReason.Should().Contain("loader");
    }

    [Fact]
    public async Task ProfileMarksCurseForgeAvailableAndAddsModpackCategoryOnlyForPackInstances()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CurseForgeKey] = "test-key",
            });
        var packInstance = await fixture.CreateInstanceAsync(
            "Pack", loader: "fabric", loaderVersion: "0.15.11");
        var plainInstance = await fixture.CreateInstanceAsync(
            "Plain", loader: "fabric", loaderVersion: "0.15.11");
        var registry = new MinecraftInstanceRegistry(fixture.Host.ModuleStore);
        await registry.SetPackAsync(packInstance, new MinecraftPackProvenance(
            "modrinth", "pack-project", "1.2.3",
            "sha256:" + new string('a', 64), "Pack One"));

        var content = await ContentAsync(fixture);

        var packProfile = await ProfileAsync(content, packInstance);
        packProfile.Categories.Single(category => category.Kind == ContentKinds.Mod)
            .Catalogs.Single(catalog => catalog.Id == "curseforge")
            .UnavailableReason.Should().BeNull();
        packProfile.Categories.Select(category => category.Kind).Should().Equal(
            ContentKinds.Mod,
            ContentKinds.ResourcePack,
            ContentKinds.ShaderPack,
            ContentKinds.Modpack);
        packProfile.Categories.Single(category => category.Kind == ContentKinds.Modpack)
            .Catalogs.Should().BeEmpty();
        packProfile.Entries.Should().Contain(entry =>
            entry.Kind == ContentKinds.Modpack && entry.Id.Contains("pack-project"));
        var packEntry = packProfile.Entries.Single(entry =>
            entry.Kind == ContentKinds.Modpack);
        packEntry.Id.Should().NotBe("modrinth:pack-project");
        packEntry.Facts["catalogId"].Should().Be("modrinth:pack-project");
        packEntry.Facts["projectUrl"]
            .Should().Be("https://modrinth.com/project/pack-project");
        packEntry.Facts["readOnlyReason"]
            .Should().Be(MinecraftContentGame.PackReadOnlyReason);

        var plainProfile = await ProfileAsync(content, plainInstance);
        plainProfile.Categories.Should().NotContain(category =>
            category.Kind == ContentKinds.Modpack);
    }

    [Fact]
    public async Task SearchHonorsSelectedSourceCompatibilityAndProviderPaging()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CurseForgeKey] = "test-key",
            });
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        string? modrinthQuery = null;
        string? curseForgeQuery = null;
        string? curseForgeKey = null;
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.modrinth.com"
                && uri.AbsolutePath == "/v2/search",
            request =>
            {
                modrinthQuery = Uri.UnescapeDataString(request.RequestUri!.Query);
                return Json("""
                    {
                      "hits": [
                        {
                          "project_id": "sodium",
                          "slug": "sodium",
                          "title": "Sodium",
                          "description": "Renderer optimization",
                          "author": "CaffeineMC",
                          "versions": [],
                          "downloads": 1000,
                          "categories": ["fabric"]
                        }
                      ],
                      "total_hits": 1,
                      "offset": 50,
                      "limit": 25
                    }
                    """);
            });
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/search",
            request =>
            {
                curseForgeQuery = request.RequestUri!.Query;
                curseForgeKey = request.Headers.TryGetValues("x-api-key", out var values)
                    ? values.Single()
                    : null;
                return Json("""
                    {
                      "data": [
                        {
                          "id": 238222,
                          "name": "JEI",
                          "slug": "jei",
                          "summary": "Recipe browser",
                          "authors": [{ "name": "mezz" }],
                          "downloadCount": 5000,
                          "links": {
                            "websiteUrl": "https://www.curseforge.com/minecraft/mc-mods/jei"
                          },
                          "isAvailable": true
                        }
                      ]
                    }
                    """);
            });

        var content = await ContentAsync(fixture);

        var modrinth = await content.SearchAsync(new ContentQuery(
            instanceId, "sodium", ContentKinds.Mod, 25)
        {
            Source = "modrinth",
            Page = 3,
        });
        var modrinthHit = modrinth.Should().ContainSingle().Subject;
        modrinthHit.Id.Should().Be("modrinth:sodium");
        modrinthHit.Name.Should().Be("Sodium");
        modrinthHit.Kind.Should().Be(ContentKinds.Mod);
        modrinthHit.Source.Should().Be("modrinth");
        modrinthHit.Summary.Should().Be("Renderer optimization");
        modrinthHit.Facts["provider"].Should().Be("modrinth");
        modrinthHit.Facts["projectId"].Should().Be("sodium");
        modrinthHit.Facts["author"].Should().Be("CaffeineMC");
        modrinthHit.Facts["downloads"].Should().Be("1000");
        modrinthHit.Facts["description"].Should().Be("Renderer optimization");
        modrinthHit.Facts["projectUrl"]
            .Should().Be("https://modrinth.com/project/sodium");
        modrinthQuery.Should().NotBeNull();
        modrinthQuery.Should()
            .Contain("limit=25")
            .And.Contain("offset=50")
            .And.Contain("versions:1.20.1")
            .And.Contain("categories:fabric");

        var curseForge = await content.SearchAsync(new ContentQuery(
            instanceId, "jei", ContentKinds.Mod, 40)
        {
            Source = "curseforge",
            Page = 2,
        });
        var curseForgeHit = curseForge.Should().ContainSingle().Subject;
        curseForgeHit.Id.Should().Be("curseforge:238222");
        curseForgeHit.Name.Should().Be("JEI");
        curseForgeHit.Kind.Should().Be(ContentKinds.Mod);
        curseForgeHit.Source.Should().Be("curseforge");
        curseForgeHit.Summary.Should().Be("Recipe browser");
        curseForgeHit.Facts["provider"].Should().Be("curseforge");
        curseForgeHit.Facts["projectId"].Should().Be("238222");
        curseForgeHit.Facts["author"].Should().Be("mezz");
        curseForgeHit.Facts["downloads"].Should().Be("5000");
        curseForgeHit.Facts["description"].Should().Be("Recipe browser");
        curseForgeHit.Facts["projectUrl"]
            .Should().Be("https://www.curseforge.com/minecraft/mc-mods/jei");
        curseForgeQuery.Should().NotBeNull();
        curseForgeQuery.Should()
            .Contain("pageSize=40")
            .And.Contain("index=40")
            .And.Contain("gameVersion=1.20.1")
            .And.Contain("modLoaderType=4");
        curseForgeKey.Should().Be("test-key");

        fixture.Http.Requests.Count(request => request.RequestUri!.Host == "api.modrinth.com")
            .Should().Be(1, "selecting Modrinth must not fan out to CurseForge");
        fixture.Http.Requests.Count(request => request.RequestUri!.Host == "api.curseforge.com")
            .Should().Be(1, "selecting CurseForge must not fan out to Modrinth");
    }

    [Fact]
    public async Task CurseForgeSearchPagesAcrossItsFiftyResultApiBatch()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CurseForgeKey] = "test-key",
            });
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "forge", loaderVersion: "47.2.0");
        var queries = new List<string>();
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/search",
            request =>
            {
                queries.Add(request.RequestUri!.Query);
                var items = queries.Count == 1
                    ? Enumerable.Range(1, 50).Select(id =>
                        $$"""{"id":{{id}},"name":"Mod {{id}}","isAvailable":true}""")
                    : Enumerable.Range(51, 5).Select(id =>
                        $$"""{"id":{{id}},"name":"Mod {{id}}","isAvailable":true}""");
                return Json($$"""{"data":[{{string.Join(",", items)}}]}""");
            });
        var content = await ContentAsync(fixture);

        var results = await content.SearchAsync(new ContentQuery(
            instanceId, string.Empty, ContentKinds.Mod, 100)
        {
            Source = "curseforge",
            Page = 1,
        });

        results.Should().HaveCount(55);
        results.First().Id.Should().Be("curseforge:1");
        results.Last().Id.Should().Be("curseforge:55");
        queries.Should().HaveCount(2);
        queries[0].Should().Contain("pageSize=50").And.Contain("index=0")
            .And.Contain("modLoaderType=1");
        queries[1].Should().Contain("pageSize=50").And.Contain("index=50");
    }

    [Fact]
    public async Task BlankSearchBrowsesCompatibleModrinthModsByDownloads()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var id = await fixture.CreateInstanceAsync("Demo", loader: "fabric", loaderVersion: "0.15.11");
        string? query = null;
        fixture.Http.Map(request => request.RequestUri is { Host: "api.modrinth.com", AbsolutePath: "/v2/search" },
            request =>
            {
                query = Uri.UnescapeDataString(request.RequestUri!.Query);
                return Json("""{"hits":[{"project_id":"A1","title":"Example","downloads":42}]}""");
            });
        var content = await ContentAsync(fixture);
        var hits = await content.SearchAsync(new ContentQuery(id, "   ", ContentKinds.Mod, 10) { Page = 2 });
        hits.Should().ContainSingle().Which.Id.Should().Be("modrinth:A1");
        query.Should().Contain("project_type:mod\"").And.Contain("categories:fabric").And.Contain("versions:")
            .And.Contain("index=downloads").And.Contain("offset=10").And.Contain("limit=10");
    }

    [Fact]
    public async Task EmptyWhitespaceQueryDiscoversThroughSelectedCurseForge()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            configuration: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CurseForgeKey] = "test-key",
            });
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        string? query = null;
        fixture.Http.Map(
            request => request.RequestUri is { } uri
                && uri.Host == "api.curseforge.com"
                && uri.AbsolutePath == "/v1/mods/search",
            request =>
            {
                query = request.RequestUri!.Query;
                return Json("""
                    {
                      "data": [
                        {
                          "id": 238222,
                          "name": "JEI",
                          "slug": "jei",
                          "summary": "Recipe browser",
                          "isAvailable": true
                        }
                      ]
                    }
                    """);
            });
        var content = await ContentAsync(fixture);

        var results = await content.SearchAsync(new ContentQuery(
            instanceId, "   ", ContentKinds.Mod, 10) { Source = "curseforge" });

        results.Should().ContainSingle().Which.Id.Should().Be("curseforge:238222");
        query.Should().NotBeNull();
        query.Should().Contain("searchFilter=&");
        fixture.Http.Requests.Should()
            .ContainSingle(request => request.RequestUri!.Host == "api.curseforge.com");
        fixture.Http.Requests.Should().NotContain(request =>
            request.RequestUri!.Host == "api.modrinth.com");
    }

    [Fact]
    public async Task InstalledPackEntriesAreNeverResolvedOrAppliedAsMods()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync(
            "Demo", loader: "fabric", loaderVersion: "0.15.11");
        var root = fixture.StorageRoot(instanceId);
        Directory.CreateDirectory(Path.Combine(root, "resourcepacks"));
        File.WriteAllText(Path.Combine(root, "resourcepacks", "Better.zip"), "placeholder");
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var content = game.Should().BeAssignableTo<IContentGame>().Subject;
        var apply = game.Should().BeAssignableTo<IContentApply>().Subject;

        var profile = await ProfileAsync(content, instanceId);
        profile.Entries.Should().Contain(entry =>
            entry.Id == "resourcepack:Better.zip"
            && entry.Kind == ContentKinds.ResourcePack);

        var resolved = await content.ResolveAsync(new ContentPlanRequest(
            instanceId, [new ContentSelection("resourcepack:Better.zip")]));
        resolved.CanApply.Should().BeFalse();
        resolved.Conflicts.Should().ContainSingle(conflict =>
            conflict.PackageId == "resourcepack:Better.zip"
            && conflict.Kind == ContentSortConflictKinds.Other
            && conflict.Message.Contains("pack", StringComparison.OrdinalIgnoreCase));

        var applying = () => apply.ApplyAsync(
            new ContentApplyRequest(
                instanceId,
                [new ContentSelection("resourcepack:Better.zip")],
                AllowDownload: true,
                Confirmed: true),
            progress: null);
        var refused = await FluentActions.Awaiting(applying)
            .Should().ThrowAsync<ContentCapabilityException>();
        refused.Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json"),
    };

    private static async Task<IContentGame> ContentAsync(MinecraftModuleFixture fixture)
    {
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        return game.Should().BeAssignableTo<IContentGame>().Subject;
    }

    private static async Task<ContentProfile> ProfileAsync(IContentGame content, string instanceId) =>
        (await content.ListProfilesAsync())
        .Single(profile => profile.InstanceId == instanceId);
}
