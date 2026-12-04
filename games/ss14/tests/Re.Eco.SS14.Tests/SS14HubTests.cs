using System.Net;
using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14HubTests
{
    [Fact]
    public async Task FetchesFromTheFallbackAndCachesTheSnapshot()
    {
        var root = TestRoot.New();
        try
        {
            var online = true;
            var handler = new FakeHandler(request =>
            {
                if (!online)
                    throw new HttpRequestException("offline");
                if (request.RequestUri!.Host == "primary.test")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway));
                return Task.FromResult(FakeHandler.Json(new[]
                {
                    new
                    {
                        address = "ss14://play.example:1212",
                        statusData = new
                        {
                            name = "Play",
                            players = 12,
                            soft_max_players = 50,
                            tags = new[] { "lang:en", "region:eu_w" },
                        },
                    },
                }));
            });
            var client = new SS14HubClient(new HttpClient(handler), new SS14HubOptions
            {
                CacheDirectory = Path.Combine(root, "cache"),
            });
            var hub = new SS14Hub
            {
                Id = "test",
                Name = "Test",
                Url = "https://primary.test/",
                FallbackUrl = "https://fallback.test/",
            };
            var snapshot = await client.FetchAsync(hub);
            snapshot.Servers.Should().ContainSingle();
            snapshot.Stale.Should().BeFalse();

            online = false;
            var cached = await client.FetchAsync(hub, refresh: true);
            cached.Stale.Should().BeTrue();
            cached.Servers.Should().ContainSingle();
            cached.Warning.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InfersSelfHostedBuildUrls()
    {
        var address = SS14Uris.Parse("ss14://play.example:1212");
        var info = new SS14ServerInfo
        {
            Address = address.Value,
            Build = new SS14ServerBuild { EngineVersion = "298.0.0", Acz = true },
        };
        var inferred = SS14ServerResolver.InferBuildUrls(info, address);
        inferred.Build!.DownloadUrl.Should().Be("http://play.example:1212/client.zip");
        inferred.Build.ManifestUrl.Should().Be("http://play.example:1212/manifest.txt");
        inferred.Build.ManifestDownloadUrl.Should().Be("http://play.example:1212/download");
    }
}
