using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

/// <summary>The CurseForge browser over canned HTTP: the search mapping, the file resolution that
/// prefers a release and skips withheld or off-CDN files, the exact-size and hash check before the
/// archive becomes visible, and the keyed transport that never echoes its key.</summary>
public sealed class CurseForgePackBrowserTests
{
    private const string Key = "cf-secret-key";

    [Fact]
    public async Task Searches_modpacks_and_maps_hits()
    {
        using var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/mods/search");
            request.RequestUri.Query.Should().Contain("gameId=432")
                .And.Contain("classId=4471")
                .And.Contain("searchFilter=better")
                .And.Contain("pageSize=10")
                .And.Contain("sortField=2")
                .And.Contain("sortOrder=desc")
                .And.Contain("gameVersion=1.20.1")
                .And.Contain("modLoaderType=4");
            request.Headers.TryGetValues("x-api-key", out var keys).Should().BeTrue();
            keys.Should().ContainSingle().Which.Should().Be(Key);
            return Json(new
            {
                data = new[]
                {
                    new
                    {
                        id = 123,
                        name = "Better MC",
                        slug = "better-mc",
                        summary = "A kitchen sink pack",
                        downloadCount = 4242,
                        authors = new[] { new { name = "Luna" } },
                        logo = new { thumbnailUrl = "https://media.forgecdn.net/icon.png" },
                        latestFilesIndexes = new[]
                        {
                            new { gameVersion = "1.20.1", modLoader = 4, fileId = 9 },
                        },
                    },
                },
            });
        });
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var hits = await browser.SearchAsync(
            "better", limit: 10, minecraftVersion: "1.20.1", loader: "fabric");

        hits.Should().ContainSingle();
        hits[0].Provider.Should().Be("curseforge");
        hits[0].ProjectId.Should().Be("123");
        hits[0].Slug.Should().Be("better-mc");
        hits[0].Title.Should().Be("Better MC");
        hits[0].Summary.Should().Be("A kitchen sink pack");
        hits[0].Author.Should().Be("Luna");
        hits[0].Downloads.Should().Be(4242);
        hits[0].IconUrl.Should().Be("https://media.forgecdn.net/icon.png");
    }

    [Fact]
    public async Task Drops_a_hit_whose_file_index_matches_another_game_or_loader()
    {
        using var handler = new StubHandler(request => Json(new
        {
            data = new[]
            {
                new
                {
                    id = 1,
                    name = "Fabric Pack",
                    slug = "fabric-pack",
                    summary = "for 1.20.1",
                    downloadCount = 1,
                    authors = new[] { new { name = "A" } },
                    logo = new { thumbnailUrl = "https://media.forgecdn.net/a.png" },
                    latestFilesIndexes = new[]
                    {
                        new { gameVersion = "1.20.1", modLoader = 4, fileId = 10 },
                    },
                },
                new
                {
                    id = 2,
                    name = "Forge Pack",
                    slug = "forge-pack",
                    summary = "for 1.19.2",
                    downloadCount = 1,
                    authors = new[] { new { name = "B" } },
                    logo = new { thumbnailUrl = "https://media.forgecdn.net/b.png" },
                    latestFilesIndexes = new[]
                    {
                        new { gameVersion = "1.19.2", modLoader = 1, fileId = 11 },
                    },
                },
            },
        }));
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var hits = await browser.SearchAsync(
            "pack", minecraftVersion: "1.20.1", loader: "fabric");

        hits.Should().ContainSingle();
        hits[0].ProjectId.Should().Be("1");
    }

    [Fact]
    public async Task Resolves_the_newest_release_file_and_skips_withheld_or_off_cdn_files()
    {
        var packBytes = Encoding.UTF8.GetBytes("cf-pack-body");
        var sha1 = Convert.ToHexStringLower(SHA1.HashData(packBytes));
        using var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/mods/777/files");
            return Json(new
            {
                data = new[]
                {
                    CannedFile(10, "1.20.1", "Fabric", 1, "2024-01-01T00:00:00Z",
                        "https://edge.forgecdn.net/files/1/0/pack.zip", packBytes.Length, sha1),
                    CannedFile(11, "1.20.1", "Fabric", 2, "2024-06-01T00:00:00Z",
                        "https://edge.forgecdn.net/files/1/1/pack.zip", packBytes.Length, sha1),
                    CannedFile(12, "1.20.1", "Fabric", 1, "2024-07-01T00:00:00Z",
                        null, packBytes.Length, sha1),
                    CannedFile(13, "1.20.1", "Fabric", 1, "2024-08-01T00:00:00Z",
                        "https://example.invalid/pack.zip", packBytes.Length, sha1),
                    CannedFile(14, "1.19.2", "Fabric", 1, "2024-09-01T00:00:00Z",
                        "https://edge.forgecdn.net/files/1/4/pack.zip", packBytes.Length, sha1),
                },
            });
        });
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var version = await browser.ResolveAsync(
            777, minecraftVersion: "1.20.1", loader: "fabric");

        version.Provider.Should().Be("curseforge");
        version.ProjectId.Should().Be("777");
        version.VersionId.Should().Be("10");
        version.FileName.Should().Be("pack.zip");
        version.ExactSize.Should().Be(packBytes.Length);
        version.Hashes["sha1"].Should().Be(sha1);
        version.GameVersions.Should().Contain("1.20.1");
    }

    [Fact]
    public async Task Resolves_an_exact_file_id()
    {
        var packBytes = Encoding.UTF8.GetBytes("exact");
        using var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v1/mods/777/files/999");
            return Json(new
            {
                data = CannedFile(999, "1.20.1", "Fabric", 1, "2024-01-01T00:00:00Z",
                    "https://mediafilez.forgecdn.net/files/9/9/pack.zip",
                    packBytes.Length, Convert.ToHexStringLower(SHA1.HashData(packBytes))),
            });
        });
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var version = await browser.ResolveAsync(
            777, 999, minecraftVersion: "1.20.1", loader: "fabric");

        version.VersionId.Should().Be("999");
        version.DownloadUrl.Host.Should().Be("mediafilez.forgecdn.net");
    }

    [Fact]
    public async Task Downloads_and_verifies_the_archive_then_reuses_the_cache()
    {
        var packBytes = Encoding.UTF8.GetBytes("cf-pack-download");
        var downloads = 0;
        using var handler = new StubHandler(request =>
        {
            downloads++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(packBytes),
            };
        });
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));
        var version = Version(packBytes);
        using var temp = new TempDirectory();

        var first = await browser.DownloadAsync(version, temp.Path);
        var second = await browser.DownloadAsync(version, temp.Path);

        first.Should().Be(second);
        File.ReadAllBytes(first).Should().Equal(packBytes);
        downloads.Should().Be(1);
    }

    [Fact]
    public async Task Refuses_an_archive_that_does_not_match_its_size_or_hash()
    {
        var packBytes = Encoding.UTF8.GetBytes("cf-pack-download");
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(packBytes),
        });
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));
        var version = Version(packBytes) with
        {
            Hashes = new Dictionary<string, string>
            {
                ["sha1"] = new string('0', 40),
            },
        };
        using var temp = new TempDirectory();

        var act = () => browser.DownloadAsync(version, temp.Path);

        await act.Should().ThrowAsync<PackResolutionException>();
        Directory.EnumerateFiles(temp.Path, "*.zip", SearchOption.AllDirectories)
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Refuses_a_download_outside_the_curseforge_cdn()
    {
        var packBytes = Encoding.UTF8.GetBytes("cf-pack");
        using var handler = new StubHandler(_ => Json(new
        {
            data = new[]
            {
                CannedFile(10, "1.20.1", "Fabric", 1, "2024-01-01T00:00:00Z",
                    "http://edge.forgecdn.net/files/1/0/pack.zip", packBytes.Length, null),
                CannedFile(11, "1.20.1", "Fabric", 1, "2024-01-01T00:00:00Z",
                    "https://example.invalid/pack.zip", packBytes.Length, null),
            },
        }));
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var act = () => browser.ResolveAsync(
            777, minecraftVersion: "1.20.1", loader: "fabric");

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*no installable modpack file*");
    }

    [Fact]
    public async Task Refuses_an_api_rejection_without_echoing_the_key()
    {
        using var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        var browser = new CurseForgePackBrowser(Key, new HttpClient(handler));

        var act = () => browser.SearchAsync("pack");

        var exception = (await act.Should().ThrowAsync<PackResolutionException>()).Which;
        exception.Message.Should().Contain("RELIB_CURSEFORGE_API_KEY");
        exception.Message.Should().NotContain(Key);
    }

    [Fact]
    public async Task Blank_api_key_relies_on_host_credential_injection_without_sending_a_header()
    {
        using var handler = new StubHandler(request =>
        {
            request.Headers.Contains("x-api-key").Should().BeFalse(
                "the host credential grant injects the admitted header");
            return Json(new { data = Array.Empty<object>() });
        });
        var browser = new CurseForgePackBrowser("  ", new HttpClient(handler));

        var hits = await browser.SearchAsync("pack");

        hits.Should().BeEmpty();
    }

    private static ModpackVersion Version(byte[] packBytes) => new(
        "curseforge",
        "777",
        "999",
        "Pack",
        "1.0",
        ["1.20.1"],
        ["Fabric"],
        new Uri("https://edge.forgecdn.net/files/9/9/pack.zip"),
        "pack.zip",
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sha1"] = Convert.ToHexStringLower(SHA1.HashData(packBytes)),
        },
        packBytes.Length,
        DateTimeOffset.Parse("2024-01-01T00:00:00Z"));

    private static object CannedFile(
        int id,
        string gameVersion,
        string loader,
        int releaseType,
        string fileDate,
        string? downloadUrl,
        long length,
        string? sha1) => new
    {
        id,
        modId = 777,
        displayName = $"Pack {id}",
        fileName = "pack.zip",
        fileDate,
        fileLength = length,
        downloadUrl,
        gameVersions = new[] { gameVersion, loader },
        hashes = sha1 is null
            ? Array.Empty<object>()
            : new[] { new { value = sha1, algo = 1 } },
        releaseType,
    };

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(value), Encoding.UTF8, "application/json"),
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
