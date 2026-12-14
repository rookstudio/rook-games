using System.Net;
using FluentAssertions;
using Re.GameKit;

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
    public async Task CarriesMirrorRequestHeadersIntoTheBuild()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "pattern",
              "Headers": {
                "X-Mirror-Token": "mirror-token"
              },
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "FullBuildUrl": "{base}/builds/{version}.pwr",
                "VersionDiscovery": {
                  "Method": "static-list",
                  "StaticVersions": [ 42 ]
                }
              }
            }
            """;
        var resolver = new HytaleMirrorResolver(new HttpClient(new EmptyHandler()), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "release");

        build.Headers.Should().ContainKey("X-Mirror-Token");
        build.Headers!["X-Mirror-Token"].Should().Be("mirror-token");
    }

    [Fact]
    public async Task SendsMirrorHeadersToVersionDiscovery()
    {
        const string descriptor = """
            {
              "SourceType": "pattern",
              "Headers": { "X-Mirror-Token": "mirror-token" },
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
        var handler = new HeaderRecordingHandler("""{"items":[{"build":7}]}""");
        var resolver = new HytaleMirrorResolver(new HttpClient(handler), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "release");

        build.Version.Should().Be("7");
        handler.SawHeader.Should().BeTrue();
    }

    [Fact]
    public void RejectsANonStringMirrorHeader()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "pattern",
              "Headers": { "X-Mirror-Token": 42 },
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "FullBuildUrl": "{base}/builds/{version}.pwr",
                "VersionDiscovery": {
                  "Method": "static-list",
                  "StaticVersions": [ 42 ]
                }
              }
            }
            """;

        var act = () => HytaleMirrorResolver.Validate(descriptor);

        act.Should().Throw<HytaleInstallException>()
            .WithMessage("*non-empty string*");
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
    public async Task ResolvesAFlatJsonIndexWithAnExplicitDigest()
    {
        const string digest =
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "json-index",
              "JsonIndex": {
                "ApiUrl": "https://mirror.test/index.json",
                "RootPath": "hytale",
                "Structure": "flat",
                "Sha256": "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"
              }
            }
            """;
        var handler = new JsonHandler("""
            {
              "hytale": {
                "release": {
                  "linux": {
                    "v5-linux-amd64.pwr": "https://mirror.test/files/v5-linux-amd64.pwr",
                    "v7-linux-amd64.pwr": "https://mirror.test/files/v7-linux-amd64.pwr"
                  }
                }
              }
            }
            """);
        var resolver = new HytaleMirrorResolver(
            new HttpClient(handler), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "release");
        build.Version.Should().Be("7");
        build.DownloadUri.ToString().Should().Be(
            "https://mirror.test/files/v7-linux-amd64.pwr");
        build.Sha256.Should().Be(digest);

        var versions = await resolver.ListVersionsAsync(descriptor, "release");
        versions.Should().Equal("7", "5");
    }

    [Fact]
    public async Task ResolvesAGroupedJsonIndexBaseGroup()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "json-index",
              "JsonIndex": {
                "ApiUrl": "https://mirror.test/index.json",
                "Structure": "grouped",
                "PlatformMapping": { "linux": "linux-x64" }
              }
            }
            """;
        var handler = new JsonHandler("""
            {
              "hytale": {
                "release": {
                  "linux-x64": {
                    "base": {
                      "v12-linux-amd64.pwr": "https://mirror.test/files/v12.pwr"
                    },
                    "patch": {
                      "v7~12-linux-amd64.pwr": "https://mirror.test/files/v7-12.pwr"
                    }
                  }
                }
              }
            }
            """);
        var resolver = new HytaleMirrorResolver(
            new HttpClient(handler), "linux", "amd64");

        var build = await resolver.ResolveAsync(descriptor, "release");

        build.Version.Should().Be("12");
        build.DownloadUri.ToString().Should().Be("https://mirror.test/files/v12.pwr");
    }

    [Fact]
    public async Task RejectsANonHttpsJsonIndex()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "json-index",
              "JsonIndex": { "ApiUrl": "http://mirror.test/index.json" }
            }
            """;
        var resolver = new HytaleMirrorResolver(
            new HttpClient(new EmptyHandler()), "linux", "amd64");

        var resolve = async () => await resolver.ResolveAsync(descriptor, "release");
        await resolve.Should().ThrowAsync<HytaleInstallException>()
            .WithMessage("*must use HTTPS*");
    }

    [Fact]
    public async Task ExposesPriorityEnabledAndHeadersThroughTheSharedSource()
    {
        const string digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string descriptor = $$"""
            {
              "SchemaVersion": 1,
              "Priority": 25,
              "Enabled": true,
              "SourceType": "pattern",
              "Headers": { "X-Mirror-Token": "mirror-token" },
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "FullBuildUrl": "{base}/builds/{version}.pwr",
                "Sha256": "{{digest}}",
                "VersionDiscovery": {
                  "Method": "static-list",
                  "StaticVersions": [ 42 ]
                }
              }
            }
            """;
        var resolver = new HytaleMirrorResolver(new HttpClient(new EmptyHandler()), "linux", "amd64");
        var source = new HytaleMirrorSource(resolver, "community", descriptor, "release");

        source.Id.Should().Be("community");
        source.Priority.Should().Be(25);
        source.Enabled.Should().BeTrue();
        var builds = await source.ListAsync();
        builds.Should().ContainSingle();
        builds[0].Version.Should().Be("42");
        builds[0].Build.Should().Be(42);
        builds[0].Headers!["X-Mirror-Token"].Should().Be("mirror-token");

        var build = await new ArtifactSourceResolver([source]).ResolveAsync();
        build.Download!.ToString().Should().Be("https://mirror.test/builds/42.pwr");
        build.ProviderDigest.Should().Be(digest);
        build.Headers!["X-Mirror-Token"].Should().Be("mirror-token");
    }

    [Fact]
    public void RejectsAnOutOfRangeMirrorPriority()
    {
        const string descriptor = """
            {
              "Priority": 1001,
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "FullBuildUrl": "{base}/builds/{version}.pwr"
              }
            }
            """;

        var read = () => HytaleMirrorResolver.ReadPolicy(descriptor);

        read.Should().Throw<HytaleInstallException>().WithMessage("*Priority*");
    }

    [Fact]
    public async Task ResolvesAGroupedJsonIndexPatchChainFromTheActualBaseline()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "json-index",
              "JsonIndex": {
                "ApiUrl": "https://mirror.test/index.json",
                "Structure": "grouped",
                "PlatformMapping": { "linux": "linux-x64" }
              }
            }
            """;
        var handler = new JsonHandler("""
            {
              "hytale": {
                "release": {
                  "linux-x64": {
                    "base": {
                      "v12-linux-amd64.pwr": "https://mirror.test/files/v12.pwr"
                    },
                    "patch": {
                      "v7~8-linux-amd64.pwr": "https://mirror.test/files/v7-8.pwr",
                      "v8~12-linux-amd64.pwr": "https://mirror.test/files/v8-12.pwr",
                      "v1~7-linux-amd64.pwr": "https://mirror.test/files/v1-7.pwr"
                    }
                  }
                }
              }
            }
            """);
        var resolver = new HytaleMirrorResolver(
            new HttpClient(handler), "linux", "amd64");

        var plan = await resolver.ResolvePatchPlanAsync(descriptor, "release", "7");

        plan.BaselineVersion.Should().Be("7");
        plan.TargetVersion.Should().Be("12");
        plan.Steps.Select(step => (step.From, step.To)).Should().Equal(
            ("7", "8"), ("8", "12"));
        plan.Steps.Select(step => step.Url.ToString()).Should().Equal(
            "https://mirror.test/files/v7-8.pwr",
            "https://mirror.test/files/v8-12.pwr");
        FluentActions.Invoking(() => ArtifactPolicy.ValidatePatchPlan(plan)).Should().NotThrow();

        var fromEight = await resolver.ResolvePatchPlanAsync(
            descriptor, "release", "8", "12");
        fromEight.Steps.Should().ContainSingle().Which.From.Should().Be("8");

        var versions = await resolver.ListVersionsAsync(descriptor, "release");
        versions.Should().BeEquivalentTo(["12", "8", "7"]);
    }

    [Fact]
    public async Task ExpandsPatternDiffPatchUrlFromTheActualBaseline()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "DiffPatchUrl": "{base}/{os}/{arch}/{branch}/{from}_to_{to}.pwr",
                "DiffBasedBranches": [ "pre-release" ],
                "VersionDiscovery": { "Method": "static-list", "StaticVersions": [ 70, 71, 72 ] }
              }
            }
            """;
        var resolver = new HytaleMirrorResolver(
            new HttpClient(new EmptyHandler()), "linux", "amd64");

        var plan = await resolver.ResolvePatchPlanAsync(descriptor, "pre-release", "70");

        plan.BaselineVersion.Should().Be("70");
        plan.TargetVersion.Should().Be("72");
        plan.Steps.Select(step => (step.From, step.To, step.Url.ToString())).Should().Equal(
            ("70", "71", "https://mirror.test/linux/amd64/pre-release/70_to_71.pwr"),
            ("71", "72", "https://mirror.test/linux/amd64/pre-release/71_to_72.pwr"));
        FluentActions.Invoking(() => ArtifactPolicy.ValidatePatchPlan(plan)).Should().NotThrow();

        var limited = await resolver.ResolvePatchPlanAsync(
            descriptor, "pre-release", "71", "72");
        limited.Steps.Should().ContainSingle().Which.From.Should().Be("71");
    }

    [Fact]
    public async Task RejectsAnUnsafeDiffPatchUrl()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "DiffPatchUrl": "http://mirror.test/{from}_to_{to}.pwr",
                "VersionDiscovery": { "Method": "static-list", "StaticVersions": [ 2 ] }
              }
            }
            """;
        var resolver = new HytaleMirrorResolver(
            new HttpClient(new EmptyHandler()), "linux", "amd64");

        var act = () => resolver.ResolvePatchPlanAsync(descriptor, "release", "1", "2");

        await act.Should().ThrowAsync<HytaleInstallException>()
            .WithMessage("*must use HTTPS*");
    }

    [Fact]
    public void RejectsAMalformedDiffBasedBranchesList()
    {
        const string descriptor = """
            {
              "SchemaVersion": 1,
              "SourceType": "pattern",
              "Pattern": {
                "BaseUrl": "https://mirror.test",
                "DiffPatchUrl": "{base}/{from}_{to}.pwr",
                "DiffBasedBranches": "release"
              }
            }
            """;

        var act = () => HytaleMirrorResolver.Validate(descriptor);

        act.Should().Throw<HytaleInstallException>()
            .WithMessage("*DiffBasedBranches*");
    }

    private sealed class EmptyHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No network was expected.");
    }

    private sealed class HeaderRecordingHandler(string body) : HttpMessageHandler
    {
        public bool SawHeader { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            SawHeader = request.Headers.TryGetValues("X-Mirror-Token", out var values)
                && string.Equals(values.Single(), "mirror-token", StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body),
            });
        }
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
