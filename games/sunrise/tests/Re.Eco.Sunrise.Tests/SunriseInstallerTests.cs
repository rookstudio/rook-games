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
                <id>tag:github.com,2008:Repository/1/dev-2026-11-24-f8aa80e</id>
                <title>Dev 2026-11-24</title>
                <updated>2026-11-24T18:00:00Z</updated>
              </entry>
              <entry>
                <id>tag:github.com,2008:Repository/1/launcher@1.3.1</id>
                <title>Sunrise Launcher 1.3.1</title>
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
                "v1.4.1",
                "dev-2026-11-24-f8aa80e",
                "dev-2026-11-24-3d34bbe");
            // A v-prefixed tag is a published release; the dev channel tags are pre-releases.
            releases.Select(release => release.Prerelease).Should().Equal(false, true, true);
            releases[1].Published.Should().Be("2026-11-24");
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
