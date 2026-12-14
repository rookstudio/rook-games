using FluentAssertions;
using Re.Eco.SS14;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ProtocolTests
{
    [Fact]
    public void ParsesBareAndSecuredAddressesWithUpstreamDefaults()
    {
        SS14Uris.TryParse("play.example:1234", out var insecure).Should().BeTrue();
        insecure.Value.Should().Be("ss14://play.example:1234");
        insecure.Port.Should().Be(1234);
        insecure.Secure.Should().BeFalse();
        SS14Uris.InfoAddress(insecure).ToString().Should().Be("http://play.example:1234/info");
        SS14Uris.ConnectUri(insecure).ToString().Should().Be("udp://play.example:1234/");

        SS14Uris.TryParse("ss14s://secure.example", out var secure).Should().BeTrue();
        secure.Value.Should().Be("ss14s://secure.example");
        secure.Port.Should().Be(443);
        SS14Uris.InfoAddress(secure).ToString().Should().Be("https://secure.example/info");

        SS14Uris.TryParse("ss14://play.example", out var defaultPort).Should().BeTrue();
        defaultPort.Port.Should().Be(1212);
        defaultPort.Value.Should().Be("ss14://play.example");
    }

    [Fact]
    public void CanonicalizesEquivalentDefaultPortLinks()
    {
        SS14Uris.Parse("ss14://play.example:1212").Value.Should().Be("ss14://play.example");
        SS14Uris.Same(
            SS14Uris.Parse("ss14://PLAY.example"),
            SS14Uris.Parse("ss14://play.example:1212")).Should().BeTrue();
    }

    [Fact]
    public void RefusesForeignSchemesAndUserInfo()
    {
        SS14Uris.TryParse("https://example.com", out _).Should().BeFalse();
        SS14Uris.TryParse("ss14://user:pass@example.com", out _).Should().BeFalse();
        SS14Uris.TryParse("", out _).Should().BeFalse();
    }

    [Fact]
    public void ParsesAndGeneratesTheRobustManifest()
    {
        var data = "hello"u8.ToArray();
        var entries = new[]
        {
            new SS14ContentEntry("Resources/Prototypes/test.yml", SS14ContentManifests.Blake2b256(data)),
        };
        var manifest = SS14ContentManifests.Generate(entries);
        var text = SS14ContentManifests.Header + "\n"
            + entries[0].Hex + " " + entries[0].Path + "\n";
        var parsed = SS14ContentManifests.Parse(System.Text.Encoding.UTF8.GetBytes(text));
        parsed.Hash.Should().Equal(manifest.Hash);
        parsed.Entries.Should().ContainSingle().Which.Path.Should().Be(entries[0].Path);
    }

    [Fact]
    public void RefusesUnsafeManifestPaths()
    {
        var text = SS14ContentManifests.Header + "\n"
            + new string('A', 64) + " ../escape\n";
        FluentActions.Invoking(() => SS14ContentManifests.Parse(
            System.Text.Encoding.UTF8.GetBytes(text)))
            .Should().Throw<SS14Exception>()
            .Which.Code.Should().Be("ss14.manifest-path");
    }

    [Fact]
    public void FiltersAndSortsServers()
    {
        var servers = new[]
        {
            View("ss14://b:1212", "Beta", 3, ["region:eu_w"]),
            View("ss14://a:1212", "Alpha", 10, ["region:am_n_e", "whitelist"]),
            View("ss14://c:1212", "Charlie", 0, []),
        };
        SS14ServerFiltering.Apply(servers, new SS14ServerFilter { Sort = "players" })
            .Select(server => server.Name).Should().Equal("Alpha", "Beta", "Charlie");
        SS14ServerFiltering.Apply(servers, new SS14ServerFilter
        {
            Region = "eu_w",
            Sort = "name",
        }).Should().ContainSingle().Which.Name.Should().Be("Beta");
        SS14ServerFiltering.Apply(servers, new SS14ServerFilter
        {
            Tag = "whitelist",
        }).Should().ContainSingle().Which.Name.Should().Be("Alpha");
    }

    [Fact]
    public void DecodesRedialCommandTokens()
    {
        var connect = Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(
            "ss14://next.example:1212"));
        var reason = Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes("server restart"));
        SS14Redial.TryDecode(
            [":RedialWait", "R" + reason, "C" + connect],
            out var uri,
            out var decoded).Should().BeTrue();
        uri.Should().NotBeNull();
        uri!.ToString().Should().StartWith("ss14://next.example");
        decoded.Should().Be("server restart");
    }

    private static SS14ServerView View(
        string address, string name, int players, IReadOnlyList<string> tags) => new(
        address,
        name,
        null,
        players,
        100,
        tags,
        SS14Tags.Value(tags, SS14Tags.RegionPrefix),
        null,
        null,
        SS14Tags.Has(tags, SS14Tags.Whitelist),
        false,
        false,
        false,
        SS14AuthMode.Optional,
        null,
        null,
        null,
        null,
        null,
        null,
        "test");
}
