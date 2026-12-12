using System.Net;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleMirrorSpeedTests
{
    private const string Descriptor = """
        {
          "schemaVersion": 1,
          "speedTest": {
            "pingUrl": "https://mirror.example/ping",
            "pingTimeoutSeconds": 3,
            "speedTestSizeBytes": 256
          },
          "cache": { "speedTestTtlMinutes": 5 },
          "pattern": {
            "baseUrl": "https://mirror.example",
            "fullBuildUrl": "{base}/{os}/{arch}/{branch}/{version}.pwr",
            "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
            "versionDiscovery": { "method": "static-list", "staticVersions": [12] }
          }
        }
        """;

    [Fact]
    public async Task ProbesAStoredMirrorAndCachesTheMeasurement()
    {
        var handler = new Handler(request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(new byte[256]),
            });
        var root = TestTree.NewRoot();
        try
        {
            var http = new HttpClient(handler);
            var installer = new HytaleInstaller(
                http,
                Path.Combine(root, "Hytale"),
                http);
            var mirror = new HytaleMirror(
                "community",
                "Community",
                "inline",
                Descriptor,
                DateTimeOffset.UtcNow);

            var first = await installer.SpeedTestMirrorsAsync([mirror], "release");
            var second = await installer.SpeedTestMirrorsAsync([mirror], "release");

            first.Should().ContainSingle();
            first[0].Result.Available.Should().BeTrue();
            first[0].Result.PingMilliseconds.Should().BeGreaterThanOrEqualTo(0);
            first[0].Result.MegabytesPerSecond.Should().BeGreaterThan(0);
            second[0].Result.TestedAt.Should().Be(first[0].Result.TestedAt);
            handler.Requests.Should().Be(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
