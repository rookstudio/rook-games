using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class ModrinthPackBrowserTests
{
    [Fact]
    public async Task Searches_modpacks_and_maps_hits()
    {
        using var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v2/search");
            request.RequestUri.Query.Should().Contain("project_type%3Amodpack");
            return Json(new
            {
                hits = new[]
                {
                    new
                    {
                        project_id = "abc",
                        slug = "better-mc",
                        title = "Better MC",
                        description = "A kitchen sink pack",
                        author = "Luna",
                        downloads = 42,
                        icon_url = "https://cdn.modrinth.com/icon.png",
                    },
                },
            });
        });
        var browser = new ModrinthPackBrowser(new HttpClient(handler));

        var hits = await browser.SearchAsync("better", limit: 10);

        hits.Should().ContainSingle();
        hits[0].ProjectId.Should().Be("abc");
        hits[0].Title.Should().Be("Better MC");
        hits[0].Author.Should().Be("Luna");
        hits[0].Downloads.Should().Be(42);
    }

    [Fact]
    public async Task Resolves_the_newest_compatible_mrpack_version()
    {
        var packBytes = Encoding.UTF8.GetBytes("mrpack");
        using var handler = new StubHandler(request =>
        {
            request.RequestUri!.AbsolutePath.Should().Be("/v2/project/abc/version");
            return Json(Versions(packBytes));
        });
        var browser = new ModrinthPackBrowser(new HttpClient(handler));

        var version = await browser.ResolveAsync(
            "abc", minecraftVersion: "1.20.1", loader: "fabric");

        version.VersionId.Should().Be("v2");
        version.FileName.Should().Be("pack.mrpack");
        version.ExactSize.Should().Be(packBytes.Length);
        version.Hashes["sha512"].Should().Be(
            Convert.ToHexStringLower(SHA512.HashData(packBytes)));
    }

    [Fact]
    public async Task Downloads_and_verifies_the_archive_then_reuses_the_cache()
    {
        var packBytes = Encoding.UTF8.GetBytes("mrpack-body");
        var downloads = 0;
        using var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith(".mrpack", StringComparison.Ordinal))
            {
                downloads++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(packBytes),
                };
            }
            return Json(Versions(packBytes));
        });
        var browser = new ModrinthPackBrowser(new HttpClient(handler));
        var version = await browser.ResolveAsync("abc");
        using var temp = new TempDirectory();

        var first = await browser.DownloadAsync(version, temp.Path);
        var second = await browser.DownloadAsync(version, temp.Path);

        first.Should().Be(second);
        File.ReadAllBytes(first).Should().Equal(packBytes);
        downloads.Should().Be(1);
    }

    [Fact]
    public async Task Refuses_an_archive_that_does_not_match_its_digest()
    {
        var packBytes = Encoding.UTF8.GetBytes("mrpack-body");
        var versions = Versions(packBytes);
        versions = JsonSerializer.Deserialize<JsonElement>(
            JsonSerializer.Serialize(versions));
        var bad = JsonSerializer.Serialize(versions)
            .Replace(
                Convert.ToHexStringLower(SHA512.HashData(packBytes)),
                new string('0', 128),
                StringComparison.Ordinal);
        using var handler = new StubHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith(".mrpack", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(packBytes),
                }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(bad, Encoding.UTF8, "application/json"),
                });
        var browser = new ModrinthPackBrowser(new HttpClient(handler));
        var version = await browser.ResolveAsync("abc");
        using var temp = new TempDirectory();

        var act = () => browser.DownloadAsync(version, temp.Path);

        await act.Should().ThrowAsync<PackResolutionException>();
        Directory.EnumerateFiles(temp.Path, "*.mrpack", SearchOption.AllDirectories)
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Refuses_a_download_outside_the_modrinth_cdn()
    {
        var packBytes = Encoding.UTF8.GetBytes("mrpack");
        using var handler = new StubHandler(request => Json(new[]
        {
            new
            {
                id = "v1",
                project_id = "abc",
                name = "Pack",
                version_number = "1.0",
                game_versions = new[] { "1.20.1" },
                loaders = new[] { "fabric" },
                date_published = "2024-01-01T00:00:00Z",
                files = new[]
                {
                    new
                    {
                        url = "https://example.invalid/pack.mrpack",
                        filename = "pack.mrpack",
                        primary = true,
                        size = packBytes.Length,
                        hashes = new
                        {
                            sha512 = Convert.ToHexStringLower(SHA512.HashData(packBytes)),
                            sha1 = Convert.ToHexStringLower(SHA1.HashData(packBytes)),
                        },
                    },
                },
            },
        }));
        var browser = new ModrinthPackBrowser(new HttpClient(handler));

        var act = () => browser.ResolveAsync("abc");

        await act.Should().ThrowAsync<PackResolutionException>();
    }

    private static object Versions(byte[] packBytes) => new[]
    {
        new
        {
            id = "v1",
            project_id = "abc",
            name = "Old Pack",
            version_number = "0.9",
            game_versions = new[] { "1.19.2" },
            loaders = new[] { "forge" },
            date_published = "2023-01-01T00:00:00Z",
            files = new[]
            {
                new
                {
                    url = "https://cdn.modrinth.com/data/abc/versions/v1/pack.mrpack",
                    filename = "pack.mrpack",
                    primary = true,
                    size = packBytes.Length,
                    hashes = new
                    {
                        sha512 = Convert.ToHexStringLower(SHA512.HashData(packBytes)),
                        sha1 = Convert.ToHexStringLower(SHA1.HashData(packBytes)),
                    },
                },
            },
        },
        new
        {
            id = "v2",
            project_id = "abc",
            name = "New Pack",
            version_number = "1.0",
            game_versions = new[] { "1.20.1" },
            loaders = new[] { "fabric" },
            date_published = "2024-06-01T00:00:00Z",
            files = new[]
            {
                new
                {
                    url = "https://cdn.modrinth.com/data/abc/versions/v2/pack.mrpack",
                    filename = "pack.mrpack",
                    primary = true,
                    size = packBytes.Length,
                    hashes = new
                    {
                        sha512 = Convert.ToHexStringLower(SHA512.HashData(packBytes)),
                        sha1 = Convert.ToHexStringLower(SHA1.HashData(packBytes)),
                    },
                },
            },
        },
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
