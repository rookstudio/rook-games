using System.Net;
using System.Net.Http;
using FluentAssertions;

namespace Re.Eco.Sunrise.Tests;

public sealed class SunriseInstallerTests
{
    [Fact]
    public async Task DiscoversOnlyGameBuildsFromThePublicFeed()
    {
        const string feed = """
            <?xml version="1.0" encoding="utf-8"?>
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry>
                <id>tag:github.com,2008:Repository/1/sdk-f8aa80e</id>
                <title>Mod SDK f8aa80e</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/v1.4.1</id>
                <title>Sunrise v1.4.1</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/launcher@1.4.1</id>
                <title>Sunrise Launcher 1.4.1</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/mod-tool</id>
                <title>Mod tool</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly-source/2026-11-20-9425651</id>
                <title>Nightly source</title>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly</id>
                <title>Nightly 2026-11-20</title>
                <updated>2026-11-20T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/nightly-2026-11-20-9425651</id>
                <title>Nightly 2026-11-20 · 9425651</title>
                <updated>2026-11-20T19:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/26.3-0.1.0</id>
                <title>Sunrise 26.3-0.1.0</title>
                <updated>2026-11-21T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/dev-2026-11-24-f8aa80e</id>
                <title>Dev 2026-11-24</title>
                <updated>2026-11-24T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/dev-2026-11-24-3d34bbe</id>
                <title>Dev 2026-11-24</title>
              </entry>
            </feed>
            """;
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-installer-{Guid.NewGuid():n}");
        try
        {
            using var http = new HttpClient(new FeedHandler(feed));
            var installer = new SunriseInstaller(new SunriseLayout(root), http);

            var releases = await installer.ReleasesAsync(CancellationToken.None);

            releases.Select(release => release.Tag).Should().Equal(
                "nightly",
                "nightly-2026-11-20-9425651",
                "26.3-0.1.0",
                "dev-2026-11-24-f8aa80e",
                "dev-2026-11-24-3d34bbe");
            releases.Select(release => release.Prerelease)
                .Should().Equal(true, true, false, true, true);
            releases[2].Published.Should().Be("2026-11-21");
            releases.Should().OnlyContain(release =>
                release.AssetUrl!.EndsWith("/" + SunriseInstaller.GameAsset(), StringComparison.Ordinal)
                && release.SumsUrl!.EndsWith("/SHA256SUMS", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FeedHandler(string feed) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(feed),
            });
    }
}
