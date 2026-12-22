using FluentAssertions;
using Re.Eco.HoYo;
using Re.GameKit;
using Re.Module.Testing;
using Re.Product;
using Re.Testing;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoUpdateTests
{
    private const string BranchResponse = """
        {
          "retcode": 0,
          "data": {
            "game_branches": [
              {
                "game": { "id": "regional", "biz": "bh3_global" },
                "main": { "tag": "8.4.0" }
              },
              {
                "game": { "id": "5TIVvvcwtM", "biz": "bh3_global" },
                "main": { "tag": "9.1.0", "package_id": "19XDCbNucU" }
              }
            ]
          }
        }
        """;

    [Fact]
    public void SelectsTheSupportedBranchFromTheHypResponse()
    {
        HoYoVersionSource.ParseLatestVersion(BranchResponse, Game.Descriptor).Should().Be("9.1.0");
    }

    [Fact]
    public async Task RefusesWhenTheSupportedBranchIsAbsent()
    {
        var response = """
            {
              "data": {
                "game_branches": [
                  { "game": { "id": "regional", "biz": "bh3_global" }, "main": { "tag": "8.4.0" } }
                ]
              }
            }
            """;
        using var tree = new TempTree();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(tree.Install(version: "9.0.0"));
        var http = new TestHttpHandler().Map(Game.Descriptor.GameBranchesUrl, response);
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var exception = await Assert.ThrowsAsync<GameUpdateException>(
            () => update.CheckAsync(null));

        exception.Code.Should().Be(GameUpdateErrorCodes.CheckFailed);
        exception.Message.Should().Contain(Game.Descriptor.BranchGameId);
        exception.Message.Should().Contain("bh3_global");
    }

    [Fact]
    public async Task ExposesTheHypBranchThroughTheSharedArtifactSource()
    {
        var http = new TestHttpHandler().Map(Game.Descriptor.GameBranchesUrl, BranchResponse);
        var source = new HoYoVersionSource(http.CreateClient(), Game.Descriptor);

        var build = await new ArtifactSourceResolver([source]).ResolveAsync();

        build.Version.Should().Be("9.1.0");
        build.Download.Should().BeNull();
        (await source.ListAsync()).Should().ContainSingle()
            .Which.Version.Should().Be("9.1.0");
    }

    [Fact]
    public async Task MapsTheHypTagOntoTheInstalledVersion()
    {
        using var tree = new TempTree();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(tree.Install(version: "9.0.0"));
        var http = new TestHttpHandler().Map(Game.Descriptor.GameBranchesUrl, BranchResponse);
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("9.0.0");
        check.AvailableVersion.Should().Be("9.1.0");
        check.Available.Should().BeTrue();
        check.Mandatory.Should().BeTrue();
        check.Source.Should().Be("hoyoplay");
        check.ExternalCommand.Should().Be("rl honkai update open --allow-launch");
        check.Detail.Should().Contain("official HoYoPlay launcher");
        check.Detail.Should().Contain("online services");
        http.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task ACurrentClientIsNotAnAvailableUpdateButStaysMandatory()
    {
        using var tree = new TempTree();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(tree.Install(version: "9.1.0"));
        var http = new TestHttpHandler().Map(Game.Descriptor.GameBranchesUrl, BranchResponse);
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var check = await update.CheckAsync(null);

        check.Available.Should().BeFalse();
        check.Mandatory.Should().BeTrue();
        check.Summary.Should().Contain("current");
    }

    [Fact]
    public async Task TheDurableOverrideAvoidsTheNetwork()
    {
        using var tree = new TempTree();
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        await settings.SetGameDirectoryAsync(tree.Install(version: "9.0.0"));
        await settings.SetLatestVersionOverrideAsync("9.2.0");
        var http = new TestHttpHandler();
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, new TestHoYoPlatform { IsWindows = false }, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var check = await update.CheckAsync(null);

        check.AvailableVersion.Should().Be("9.2.0");
        check.Available.Should().BeTrue();
        check.Detail.Should().Contain("pinned");
        http.Requests.Should().BeEmpty("the durable override replaces the HYP request");
    }

    [Fact]
    public async Task ASteamInstallIsStoreOwnedEvenWhenHypIsDown()
    {
        using var tree = new TempTree();
        var root = tree.Install(version: "8.0.0");
        var settings = new HoYoSettingsStore(new InMemoryStore(), Game.Descriptor);
        var platform = new TestHoYoPlatform { IsWindows = true }
            .SetRegistry(Game.Descriptor.SteamRegistryKey!, root);
        var http = new TestHttpHandler().Map(
            Game.Descriptor.GameBranchesUrl,
            "upstream failure",
            System.Net.HttpStatusCode.InternalServerError);
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, platform, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().Be("8.0.0");
        check.AvailableVersion.Should().BeNull("Steam's build is never compared with the HYP tag");
        check.Available.Should().BeFalse("Steam owns the update");
        check.Mandatory.Should().BeTrue("the ecosystem still refuses a stale client");
        check.Source.Should().Be("steam");
        check.ExternalCommand.Should().Be("rl honkai update open --allow-launch");
        check.Summary.Should().Contain("not compared");
        check.Detail.Should().Contain("no HYP request");
        http.Requests.Should().BeEmpty("a Steam install never depends on a HYP outage");
    }

    [Fact]
    public async Task ASteamInstallWithAnUnknownVersionDoesNotBlockOnAGuessedClient()
    {
        var store = new InMemoryStore();
        var settings = new HoYoSettingsStore(store, Game.Descriptor);
        var platform = new TestHoYoPlatform { IsWindows = true }
            .SetRegistry(Game.Descriptor.SteamRegistryKey!, null);
        var http = new TestHttpHandler().Map(Game.Descriptor.GameBranchesUrl, BranchResponse);
        var update = new HoYoClientUpdate(Game.Descriptor, new HoYoDiscovery(Game.Descriptor, platform, settings),
            settings,
            new HoYoVersionSource(http.CreateClient(), Game.Descriptor));

        var check = await update.CheckAsync(null);

        check.InstalledVersion.Should().BeNull();
        check.Available.Should().BeFalse("a Steam install without a path has no version to compare");
        check.Mandatory.Should().BeTrue();
        check.Detail.Should().Contain("Steam");
        http.Requests.Should().BeEmpty();
    }
}
