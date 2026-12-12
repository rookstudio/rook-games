using System.Net;
using System.Text;
using FluentAssertions;
using Re.GameKit;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleMirrorPolicyTests
{
    private const string Descriptor = """
        {
          "schemaVersion": 1,
          "priority": 7,
          "enabled": true,
          "speedTest": {
            "pingUrl": "https://mirror.example/ping",
            "pingTimeoutSeconds": 9,
            "speedTestSizeBytes": 1048576
          },
          "cache": {
            "indexTtlMinutes": 12,
            "speedTestTtlMinutes": 34
          },
          "pattern": {
            "baseUrl": "https://mirror.example",
            "fullBuildUrl": "{base}/{os}/{arch}/{branch}/{version}.pwr",
            "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
            "versionDiscovery": {
              "method": "json-api",
              "url": "versions.json",
              "jsonPath": "versions"
            }
          }
        }
        """;

    [Fact]
    public void ReadsSpeedAndCacheSectionsAndAppliesThemToTheSource()
    {
        var policy = HytaleMirrorResolver.ReadPolicy(Descriptor);

        policy.Priority.Should().Be(7);
        policy.SpeedTest.Should().NotBeNull();
        policy.SpeedTest!.PingUri.Should().Be(new Uri("https://mirror.example/ping"));
        policy.SpeedTest.Timeout.Should().Be(TimeSpan.FromSeconds(9));
        policy.SpeedTest.SampleBytes.Should().Be(1024 * 1024);
        policy.Cache.Should().NotBeNull();
        policy.Cache!.IndexTtl.Should().Be(TimeSpan.FromMinutes(12));
        policy.Cache.SpeedTestTtl.Should().Be(TimeSpan.FromMinutes(34));

        var source = new HytaleMirrorSource(
            new HytaleMirrorResolver(new HttpClient()),
            "community",
            Descriptor,
            "release");
        source.SpeedTest.Should().NotBeNull();
        source.SpeedTest!.PingUri.Should().Be(new Uri("https://mirror.example/ping"));
        source.SpeedTest.CacheLifetime.Should().Be(TimeSpan.FromMinutes(34));
    }

    [Fact]
    public async Task VersionDiscoveryUsesTheDescriptorTtlCache()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"versions":[1,2,3]}""",
                Encoding.UTF8,
                "application/json"),
        });
        var cache = new ArtifactCache();
        var resolver = new HytaleMirrorResolver(new HttpClient(handler), cache);

        var first = await resolver.ListVersionsAsync(Descriptor, "release");
        var second = await resolver.ListVersionsAsync(Descriptor, "release");

        first.Should().Equal("3", "2", "1");
        second.Should().Equal(first);
        handler.Requests.Should().Be(1);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        private int _requests;

        public int Requests => Volatile.Read(ref _requests);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requests);
            return Task.FromResult(respond(request));
        }
    }
}
