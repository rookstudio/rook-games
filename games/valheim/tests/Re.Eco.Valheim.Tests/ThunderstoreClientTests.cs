using System.Net;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Valheim.Tests;

public sealed class ThunderstoreClientTests
{
    [Fact]
    public async Task SearchReadsPagesAndSendsTheUserAgent()
    {
        var page = """
            {
              "count": 2,
              "results": [
                {
                  "namespace": "Jotunn",
                  "name": "Jotunn",
                  "description": "Library",
                  "download_count": 100,
                  "last_updated": "2026-01-02T03:04:05Z",
                  "is_deprecated": false,
                  "icon_url": null,
                  "unknown_extra": 7
                }
              ]
            }
            """;
        var handler = new FakeHandler(_ => FakeHandler.Json(page));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var result = await client.SearchAsync("Jotunn", 10, default);

        result.TotalCount.Should().Be(2);
        result.Packages.Should().ContainSingle()
            .Which.FullName.Should().Be("Jotunn-Jotunn");
        handler.Requests.Should().ContainSingle()
            .Which.Headers.GetValues("User-Agent").Should().Contain(ThunderstoreClient.UserAgent);
    }

    [Fact]
    public async Task SearchRanksNameMatchesAboveDescriptionHits()
    {
        var page = """
            {
              "count": 3,
              "results": [
                { "namespace": "Other", "name": "Recent", "description": "mentions Jotunn" },
                { "namespace": "Other", "name": "JotunnPlus", "description": "addon" },
                { "namespace": "ValheimModding", "name": "Jotunn", "description": "library" }
              ]
            }
            """;
        var handler = new FakeHandler(_ => FakeHandler.Json(page));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var result = await client.SearchAsync("Jotunn", 2, default);

        result.Packages.Select(package => package.FullName)
            .Should().Equal("ValheimModding-Jotunn", "Other-JotunnPlus");
    }

    [Fact]
    public async Task LatestAndExactVersionMapTheExperimentalEndpoint()
    {
        var json = """
            {
              "namespace": "denikson",
              "name": "BepInExPack_Valheim",
              "latest": {
                "version_number": "5.4.2360",
                "download_url": "https://cdn.test/pack.zip",
                "dependencies": ["denikson-BepInExPack_Valheim-5.4.2333"],
                "extra": true
              }
            }
            """;
        var handler = new FakeHandler(_ => FakeHandler.Json(json));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var latest = await client.GetLatestAsync("denikson", "BepInExPack_Valheim", default);

        latest.Version.Should().Be("5.4.2360");
        latest.Dependencies.Should().ContainSingle();
        latest.DownloadUrl.Should().Be("https://cdn.test/pack.zip");
    }

    [Fact]
    public async Task DownloadReturnsBytes()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([1, 2, 3]),
        });
        var client = new ThunderstoreClient(new HttpClient(handler));
        var version = new ThunderstorePackageVersion(
            "a", "b", "1.0.0", null, "https://cdn.test/a.zip", [], null);

        var bytes = await client.DownloadAsync(version, default);

        bytes.Should().Equal([1, 2, 3]);
    }

    [Fact]
    public async Task NotFoundIsTyped()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var act = () => client.GetLatestAsync("a", "b", default);

        await act.Should().ThrowAsync<ThunderstoreNotFoundException>();
    }

    [Fact]
    public async Task RateLimitIsTyped()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(
            HttpStatusCode.TooManyRequests));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var act = () => client.SearchAsync("x", 5, default);

        await act.Should().ThrowAsync<ThunderstoreRateLimitedException>();
    }

    [Fact]
    public async Task TransportFailureIsTyped()
    {
        var handler = new FakeHandler(_ => throw new HttpRequestException("offline"));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var act = () => client.SearchAsync("x", 5, default);

        await act.Should().ThrowAsync<ThunderstoreNetworkException>();
    }

    [Fact]
    public async Task UnreadableJsonIsTyped()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("{not json"));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var act = () => client.GetLatestAsync("a", "b", default);

        await act.Should().ThrowAsync<ThunderstoreNetworkException>();
    }

    [Fact]
    public async Task CancellationPropagates()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        var handler = new FakeHandler(_ => FakeHandler.Json("{}"));
        var client = new ThunderstoreClient(new HttpClient(handler));

        var act = () => client.SearchAsync("x", 5, source.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}
