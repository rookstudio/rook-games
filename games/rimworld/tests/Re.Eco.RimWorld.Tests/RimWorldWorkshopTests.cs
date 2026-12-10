using System.Text.Json;
using FluentAssertions;
using Re.Steam;

namespace Re.Eco.RimWorld.Tests;

public sealed class RimWorldWorkshopTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Theory]
    [InlineData("2557224146", 2557224146UL)]
    [InlineData(" https://steamcommunity.com/sharedfiles/filedetails/?id=2557224146 ", 2557224146UL)]
    [InlineData("https://steamcommunity.com/sharedfiles/filedetails/?id=2557224146&searchtext=dub", 2557224146UL)]
    [InlineData("steam://url/CommunityFilePage/2557224146", 2557224146UL)]
    public void ReadsAnIdFromEveryShippingForm(string value, ulong expected)
    {
        RimWorldWorkshopCatalog.TryParseId(value, out var id).Should().BeTrue();
        id.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CalamityMod")]
    [InlineData("0")]
    [InlineData("https://steamcommunity.com/sharedfiles/filedetails/")]
    public void RefusesSomethingThatIsNotAnId(string value) =>
        RimWorldWorkshopCatalog.TryParseId(value, out _).Should().BeFalse();

    [Fact]
    public async Task CatalogRejectsAnItemFromAnotherApp()
    {
        using var http = new HttpClient(new JsonHandler("""
            { "response": { "publishedfiledetails": [
                { "publishedfileid": "42", "result": 1, "title": "Other game",
                  "consumer_app_id": 730, "time_updated": 1700000000, "file_size": 10 }
            ] } }
            """));
        var catalog = new RimWorldWorkshopCatalog(http);

        var resolution = await catalog.ResolveAsync([42]);

        resolution.Entries.Should().BeEmpty();
        resolution.Warnings.Should().ContainSingle()
            .Which.Should().Contain("730");
    }

    [Fact]
    public async Task CatalogReadsTitleAndStampWithoutAKey()
    {
        string? body = null;
        using var http = new HttpClient(new JsonHandler(
            """
            { "response": { "publishedfiledetails": [
                { "publishedfileid": "2557224146", "result": 1, "title": "Vanilla Expanded",
                  "consumer_app_id": 294100, "time_updated": 1700000100, "file_size": 4096,
                  "preview_url": "https://example/preview.jpg" }
            ] } }
            """,
            body: text => body = text));
        var catalog = new RimWorldWorkshopCatalog(http);

        var resolution = await catalog.ResolveAsync([2557224146]);

        resolution.Entries.Should().ContainSingle();
        resolution.Entries[0].Title.Should().Be("Vanilla Expanded");
        resolution.Entries[0].TimeUpdated.Should().Be(1700000100);
        body.Should().Contain("publishedfileids%5B0%5D=2557224146");
    }

    [Fact]
    public void FindsOneWrapperFolderAboveAboutXml()
    {
        var game = _tree.CreateGame();
        var mod = _tree.CreateMod(game, "Vanilla Expanded", "vanillaexpanded.core");

        RimWorldWorkshop.FindModRoot(Path.Combine(game, "Mods")).Should().Be(mod);
        RimWorldWorkshop.FindModRoot(Path.Combine(game, "Nowhere")).Should().BeNull();
    }

    [Fact]
    public async Task InstallRefusesWithoutLaunchConsent()
    {
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: null,
            client: null);

        var act = () => workshop.InstallAsync([42], allowLaunch: false);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Steam was not found*");
    }

    [Fact]
    public async Task AnEmptyRecordReportsNoUpdatesAndNoNetwork()
    {
        var workshop = new RimWorldWorkshop(_tree.Combine("data"));

        var report = workshop.Outdated();

        report.Items.Should().BeEmpty();
        report.Updates.Should().BeEmpty();
        report.Warnings.Should().BeEmpty();
        (await workshop.UpdateAsync(allowLaunch: false)).Installed.Should().BeEmpty();
    }

    [Fact]
    public void TheRecordRoundTripsThroughTheJournal()
    {
        var root = _tree.Combine("data");
        var workshop = new RimWorldWorkshop(root);
        var journal = new TestJournal();
        var record = new RimWorldWorkshopRecord(
            RimWorldWorkshopRecord.CurrentSchemaVersion,
            [new RimWorldWorkshopRecordItem(
                2557224146, "vanillaexpanded.core", "Vanilla Expanded", 1700000100,
                DateTimeOffset.UnixEpoch)]);

        workshop.Save(record, journal);

        journal.Applications.Should().ContainSingle();
        var written = JsonSerializer.Deserialize<RimWorldWorkshopRecord>(
            File.ReadAllText(workshop.RecordPath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        written!.Items.Should().ContainSingle()
            .Which.PackageId.Should().Be("vanillaexpanded.core");
        workshop.Read().Items[0].TimeUpdated.Should().Be(1700000100);
    }

    private sealed class JsonHandler(string json, Action<string>? body = null)
        : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                body?.Invoke(await request.Content.ReadAsStringAsync(cancellationToken));
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }
}
