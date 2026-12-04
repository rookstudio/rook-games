using System.Net;
using FluentAssertions;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleMirrorTests
{
    [Fact]
    public async Task ResolvesTheNewestStaticBuildWithPlatformMappings()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "Id": "community",
              "Name": "Community",
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test/patches",
                "FullBuildUrl": "{base}/{os}/{arch}/{branch}/0_to_{version}.pwr",
                "OsMapping": { "linux": "linux" },
                "ArchMapping": { "amd64": "x64" },
                "BranchMapping": { "pre-release": "prerelease" },
                "VersionDiscovery": {
                  "Method": "static-list",
                  "StaticVersions": [ 7, 42, 9 ]
                }
              }
            }
            """;
        var resolver = new HytaleMirrorResolver(new HttpClient(new EmptyHandler()), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "pre-release");

        build.Version.Should().Be("42");
        build.Branch.Should().Be("pre-release");
        build.DownloadUri.ToString().Should().Be(
            "https://mirror.test/patches/linux/x64/prerelease/0_to_42.pwr");
    }

    [Fact]
    public async Task ResolvesTheNewestJsonApiBuild()
    {
        const string descriptor = """
            {
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "FullBuildUrl": "{base}/builds/{version}.pwr",
                "VersionDiscovery": {
                  "Method": "json-api",
                  "Url": "{base}/versions",
                  "JsonPath": "items[].build"
                }
              }
            }
            """;
        var handler = new JsonHandler("""
            {"items":[{"build":3},{"build":18},{"build":11}]}
            """);
        var resolver = new HytaleMirrorResolver(
            new HttpClient(handler), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "release");

        build.Version.Should().Be("18");
        build.DownloadUri.ToString().Should().Be("https://mirror.test/builds/18.pwr");
    }

    [Fact]
    public async Task RejectsAnUnsupportedJsonIndexDescriptor()
    {
        const string descriptor = """
            {
              "SourceType": "json-index",
              "JsonIndex": { "ApiUrl": "https://mirror.test/api" }
            }
            """;
        var resolver = new HytaleMirrorResolver(
            new HttpClient(new EmptyHandler()), "linux", "amd64");

        var resolve = async () => await resolver.ResolveAsync(descriptor, "release");
        await resolve.Should().ThrowAsync<HytaleInstallException>()
            .WithMessage("*not supported*pattern*");
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No network was expected.");
    }

    private sealed class JsonHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
    }
}
