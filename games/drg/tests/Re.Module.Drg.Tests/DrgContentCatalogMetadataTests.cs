using System.IO.Compression;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg.Tests;

/// <summary>Project metadata stays truthful on catalogue search and installed profile records:
/// real mod.io names and authors, numeric downloads and byte sizes, a validated HTTPS project
/// page, and a catalogId that still matches search when the profile entry id differs.</summary>
public sealed class DrgContentCatalogMetadataTests
{
    private const string CatalogPrefix = "https://mod.io/v1/games/@drg/mods?_limit=";
    private const string MainUri = "https://mod.io/v1/games/@drg/mods/@mod-hub";
    private const string AliasMainUri = "https://mod.io/v1/games/@drg/mods/@Alias-Slug";
    private const string FileUri = "https://mod.io/v1/games/@drg/mods/1792770/files/4904179";
    private const string DownloadUri = "https://cdn.test/modhub.zip";

    [Fact]
    public async Task SearchMapsProjectMetadataWithoutFollowingHomepageOrExtraRequests()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, "mod-hub", "mod-hub");

        var packages = await Content(fixture).SearchAsync(
            new ContentQuery("default", "hub", Limit: 5));

        var package = packages.Should().ContainSingle().Subject;
        package.Id.Should().Be("modio:mod-hub");
        package.Name.Should().Be("Mod Hub");
        package.Summary.Should().Be("Hub helpers");
        package.Badge!.Label.Should().Be(DrgContentGame.BadgeApprovedLabel);
        package.Facts["author"].Should().Be("Ghost Ship Games");
        package.Facts["downloads"].Should().Be("4321");
        package.Facts["size"].Should().Be("123");
        package.Facts["projectUrl"].Should().Be("https://mod.io/g/drg/m/mod-hub");
        package.Facts.Values.Should().NotContain("https://example.invalid/home");
        fixture.Http.Requests.Should().ContainSingle(request =>
            request.RequestUri!.ToString().StartsWith(CatalogPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptySearchQueryBrowsesTheCatalogueWithoutASearchParameter()
    {
        await using var fixture = await StartedAsync();
        MapCatalog(fixture, "mod-hub", "mod-hub");

        var packages = await Content(fixture).SearchAsync(
            new ContentQuery("default", "  ", Limit: 5));

        packages.Should().ContainSingle(package => package.Id == "modio:mod-hub");
        fixture.Http.Requests.Should().ContainSingle(request =>
            request.RequestUri!.ToString().StartsWith(CatalogPrefix, StringComparison.Ordinal)
            && !request.RequestUri.Query.Contains("_q=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchOmitsMissingMetadataAndSanitizesProjectUrl()
    {
        await using var fixture = await StartedAsync();
        fixture.Http.Map(
            request => request.RequestUri!.ToString()
                .StartsWith(CatalogPrefix, StringComparison.Ordinal),
            _ => Json("""
            {
              "data": [
                {
                  "id": 2500,
                  "name": "Minimal Mod",
                  "name_id": "minimal-mod",
                  "homepage_url": "https://tracker.example.invalid/mod",
                  "profile_url": "http://mod.io/g/drg/m/minimal-mod",
                  "tags": [{ "name": "Sandbox" }],
                  "modfile": {
                    "id": 5000,
                    "filename": "minimal.zip",
                    "filesize": 64,
                    "version": "0.1"
                  }
                }
              ]
            }
            """));

        var package = (await Content(fixture).SearchAsync(
            new ContentQuery("default", "", Limit: 5))).Should().ContainSingle().Subject;

        package.Name.Should().Be("Minimal Mod");
        package.Badge!.Label.Should().Be(DrgContentGame.BadgeSandboxLabel);
        package.Facts.Should().NotContainKey("author");
        package.Facts.Should().NotContainKey("downloads");
        package.Facts.Should().NotContainKey("description");
        package.Facts["projectUrl"].Should().Be("https://mod.io/g/drg/m/minimal-mod");
        package.Facts.Values.Should().NotContain("https://tracker.example.invalid/mod");
    }

    [Fact]
    public async Task ApplyPersistsMetadataAndCatalogIdWhenProfileEntryIdDiffers()
    {
        await using var fixture = await StartedAsync();
        var pak = ZipOfPak(fixture.CreatePak("ModHub.pak"));
        MapCatalog(fixture, "Alias-Slug", "mod-hub", pak);
        using var http = new HttpClient(fixture.Http);
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout, codec: TestPakCodec.Instance),
            http,
            () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);

        var applied = await content.ApplyAsync(
            new ContentApplyRequest(
                "default",
                [new ContentSelection("modio:Alias-Slug")],
                Confirmed: true,
                AllowDownload: true),
            progress: null);

        applied.Applied.Should().BeTrue();
        var appliedPackage = applied.Packages.Should().ContainSingle().Subject;
        appliedPackage.Id.Should().Be("modio:Alias-Slug");
        appliedPackage.Facts["catalogId"].Should().Be("modio:mod-hub");
        appliedPackage.Facts["description"].Should().Be("Hub helpers description.");
        appliedPackage.Facts["projectUrl"].Should().Be("https://mod.io/g/drg/m/mod-hub");
        var requests = fixture.Http.Requests.Count;
        var listed = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
        fixture.Http.Requests.Should().HaveCount(requests, "profile listing is local-only");
        listed.RequiresDeployment.Should().BeTrue();
        var entry = listed.Entries.Should().ContainSingle().Subject;
        entry.Id.Should().Be("modio:Alias-Slug");
        entry.Enabled.Should().BeTrue();
        entry.Order.Should().Be(0);
        entry.Badge!.Label.Should().Be(DrgContentGame.BadgeVerifiedLabel);
        entry.Facts["catalogId"].Should().Be("modio:mod-hub");
        entry.Facts["catalogId"].Should().NotBe(entry.Id);
        entry.Facts["author"].Should().Be("Ghost Ship Games");
        entry.Facts["downloads"].Should().Be("4321");
        entry.Facts["description"].Should().Be("Hub helpers description.");
        entry.Facts["projectUrl"].Should().Be("https://mod.io/g/drg/m/mod-hub");
        profiles.Read("default").Mods.Should().ContainSingle(mod =>
            mod.ModIoNameId == "mod-hub"
            && mod.ModIoAuthor == "Ghost Ship Games"
            && mod.ModIoDownloads == 4321L
            && mod.ModIoDescription == "Hub helpers description."
            && mod.ModIoProjectUrl == "https://mod.io/g/drg/m/mod-hub");
    }

    [Fact]
    public async Task InstalledFactsMatchLegacyIdsAndNeverExposeArbitraryProjectUrls()
    {
        await using var fixture = await StartedAsync();
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        profiles.Save(profiles.Read("default") with
        {
            Mods =
            [
                new DrgProfileMod(
                    "Legacy Mod",
                    true,
                    new string('1', 64),
                    128,
                    "https://mod.io/g/drg/m/Mod-Hub",
                    "https://mod.io/g/drg/m/Mod-Hub",
                    "V11",
                    "../../../",
                    [],
                    [],
                    DateTimeOffset.UtcNow,
                    1792770,
                    4904179,
                    "1.0",
                    [],
                    "approved",
                    ModIoProjectUrl: "http://mod.io/g/drg/m/legacy-mod"),
                new DrgProfileMod(
                    "Arbitrary Url Mod",
                    true,
                    new string('2', 64),
                    64,
                    "https://example.invalid/mod.pak",
                    "https://example.invalid/mod.pak",
                    "V11",
                    "../../../",
                    [],
                    [],
                    DateTimeOffset.UtcNow,
                    2600,
                    6000,
                    "2.0",
                    [],
                    "sandbox",
                    ModIoProjectUrl: "https://example.invalid/project"),
                new DrgProfileMod(
                    "Local Mod",
                    true,
                    new string('3', 64),
                    32,
                    "/tmp/Local Mod.pak",
                    null,
                    "V11",
                    "../../../",
                    [],
                    [],
                    DateTimeOffset.UtcNow),
            ],
        });
        using var http = new HttpClient(fixture.Http);
        var mods = new DrgMods(
            layout,
            profiles,
            new DrgIntegrator(layout, codec: TestPakCodec.Instance),
            http,
            () => false);
        var content = new DrgContentGame(profiles, mods, _ => Task.CompletedTask);

        var listed = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;

        fixture.Http.Requests.Should().BeEmpty("listing installed profiles never fetches metadata");
        var legacy = listed.Entries.Single(entry => entry.Name == "Legacy Mod");
        legacy.Id.Should().Be("modio:Mod-Hub");
        legacy.Facts["catalogId"].Should().Be("modio:mod-hub");
        legacy.Facts["projectUrl"].Should().Be("https://mod.io/g/drg/m/Mod-Hub");
        legacy.Facts.Should().NotContainKey("author");
        legacy.Facts.Should().NotContainKey("downloads");
        legacy.Facts.Should().NotContainKey("description");
        legacy.Badge!.Label.Should().Be(DrgContentGame.BadgeApprovedLabel);
        legacy.Order.Should().Be(0);

        var arbitrary = listed.Entries.Single(entry => entry.Name == "Arbitrary Url Mod");
        arbitrary.Facts.Should().NotContainKey("projectUrl");
        arbitrary.Facts["catalogId"].Should().Be("modio:2600");
        arbitrary.Badge!.Label.Should().Be(DrgContentGame.BadgeSandboxLabel);
        arbitrary.Order.Should().Be(1);

        var local = listed.Entries.Single(entry => entry.Name == "Local Mod");
        local.Facts.Should().NotContainKey("catalogId");
        local.Facts.Should().NotContainKey("author");
        local.Facts.Should().NotContainKey("projectUrl");
        local.Order.Should().Be(2);
    }

    private static async Task<DrgModuleFixture> StartedAsync()
    {
        var fixture = await DrgModuleFixture.StartAsync();
        await fixture.Ok("--json", "drg", "profiles", "create", "default");
        await fixture.Ok("--json", "drg", "profiles", "use", "default", "--yes");
        return fixture;
    }

    private static IContentGame Content(DrgModuleFixture fixture) =>
        fixture.Host.Games.Single(game => game.Id == "eco:drg")
            .Should().BeAssignableTo<IContentGame>().Subject;

    private static void MapCatalog(
        DrgModuleFixture fixture,
        string routeSlug,
        string canonicalSlug,
        byte[]? pak = null)
    {
        var mainUri = routeSlug == "mod-hub" ? MainUri : AliasMainUri;
        fixture.Http.Map(
            request => request.RequestUri!.ToString()
                .StartsWith(CatalogPrefix, StringComparison.Ordinal),
            _ => Json($$"""
            {
              "data": [
                {
                  "id": 1792770,
                  "name": "Mod Hub",
                  "name_id": "{{canonicalSlug}}",
                  "summary": "Hub helpers",
                  "homepage_url": "https://example.invalid/home",
                  "profile_url": "https://mod.io/g/drg/m/{{canonicalSlug}}",
                  "submitted_by": { "username": "Ghost Ship Games" },
                  "stats": { "downloads_total": 4321 },
                  "tags": [{ "name": "Approved" }],
                  "modfile": {
                    "id": 4904179,
                    "filename": "modhub.zip",
                    "filesize": 123,
                    "version": "1.2.5"
                  }
                }
              ]
            }
            """));
        fixture.Http.Map(request => request.RequestUri!.ToString() == mainUri, _ => Json($$"""
        {
          "id": 1792770,
          "name": "Mod Hub",
          "name_id": "{{canonicalSlug}}",
          "summary": "Hub helpers",
          "description": "<p>Hub <b>helpers</b> description.</p>",
          "homepage_url": "https://example.invalid/home",
          "profile_url": "https://mod.io/g/drg/m/{{canonicalSlug}}",
          "submitted_by": { "username": "Ghost Ship Games" },
          "stats": { "downloads_total": 4321 },
          "dependencies": false,
          "tags": [{ "name": "Verified" }],
          "modfile": {
            "id": 4904179,
            "filename": "modhub.zip",
            "filesize": {{pak?.Length ?? 123}},
            "version": "1.2.5",
            "download": { "binary_url": "{{DownloadUri}}" }
          }
        }
        """));
        fixture.Http.Map(request => request.RequestUri!.ToString() == FileUri, _ => Json($$"""
        {
          "id": 4904179,
          "filename": "modhub.zip",
          "filesize": {{pak?.Length ?? 123}},
          "version": "1.2.5",
          "download": { "binary_url": "{{DownloadUri}}" }
        }
        """));
        if (pak is null)
            return;
        fixture.Http.Map(
            request => request.RequestUri!.ToString() == DownloadUri,
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pak),
            });
    }

    private static HttpResponseMessage Json(string content) =>
        new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private static byte[] ZipOfPak(string pakPath)
    {
        var zip = Path.Combine(Path.GetDirectoryName(pakPath)!, "modhub.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pakPath, Path.GetFileName(pakPath));
        return File.ReadAllBytes(zip);
    }
}
