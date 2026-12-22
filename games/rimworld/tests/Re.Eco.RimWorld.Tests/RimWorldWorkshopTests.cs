using System.Globalization;
using System.Text;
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
    public async Task ExpandsACollectionIntoItsChildrenAndLeavesOrdinaryItems()
    {
        using var http = new HttpClient(new CollectionHandler("""
            { "response": { "collectiondetails": [
                { "publishedfileid": "999", "result": 1, "children": [
                    { "publishedfileid": "111", "sortorder": 0, "filetype": 0 },
                    { "publishedfileid": "222", "sortorder": 1, "filetype": 0 }
                ] }
            ] } }
            """));
        var catalog = new RimWorldWorkshopCatalog(http);

        var expansion = await catalog.ExpandAsync([999, 333]);

        expansion.Collections.Should().ContainSingle().Which.Id.Should().Be(999);
        expansion.Files.Should().Equal(111, 222, 333);
        expansion.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task CollectionExpansionWarnsWhenTheRequestIsTruncated()
    {
        using var http = new HttpClient(new CollectionHandler(
            """{ "response": { "collectiondetails": [] } }"""));
        var catalog = new RimWorldWorkshopCatalog(http);

        var expansion = await catalog.ExpandAsync(
            Enumerable.Range(1, 101).Select(index => (ulong)index).ToArray());

        expansion.Files.Should().HaveCount(100);
        expansion.Warnings.Should().Contain(warning => warning.Contains("first 100"));
    }

    [Fact]
    public async Task ACollectionTimeoutLeavesTheRequestedIdsIntact()
    {
        using var http = new HttpClient(new TimeoutHandler());
        var catalog = new RimWorldWorkshopCatalog(http);

        var expansion = await catalog.ExpandAsync([999]);

        expansion.Files.Should().Equal(999);
        expansion.Warnings.Should().ContainSingle()
            .Which.Should().Contain("could not be resolved");
    }

    [Fact]
    public async Task ACollectionEndpointFailureLeavesTheRequestedIdsIntact()
    {
        using var http = new HttpClient(new CollectionHandler(
            "{}",
            System.Net.HttpStatusCode.InternalServerError));
        var catalog = new RimWorldWorkshopCatalog(http);

        var expansion = await catalog.ExpandAsync([999]);

        expansion.Collections.Should().BeEmpty();
        expansion.Files.Should().Equal(999);
        expansion.Warnings.Should().ContainSingle().Which.Should().Contain("collection endpoint");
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
            handoff: null);

        var act = () => workshop.InstallAsync([42], allowLaunch: false);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Steam was not found*");
    }

    [Fact]
    public async Task InstallHandsOffTheWorkshopDownloadInsteadOfStartingSteam()
    {
        _tree.Write("steam/steam.sh", "#!/bin/sh\n");
        var (steam, _) = CreateWorkshop((111, 1000, "author.one", "One"));
        var handoff = new RecordingHandoff();
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: steam,
            handoff: handoff,
            downloadTimeout: TimeSpan.FromSeconds(1),
            delay: (_, _) => Task.CompletedTask);

        var result = await workshop.InstallAsync([111], allowLaunch: true);

        result.Installed.Should().ContainSingle().Which.PackageId.Should().Be("author.one");
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be(steam.Executable);
        request.Name.Should().Be(RimWorldSteamHandoff.StoreAppLaunchable);
        request.Arguments.Should().ContainInOrder(
            "+workshop_download_item", "294100", "111");
    }

    private sealed class RecordingHandoff : Re.Platform.IExternalHandoff
    {
        public List<Re.Platform.ExternalHandoffRequest> Requests { get; } = [];

        public Task<Re.Platform.ExternalHandoffResult> HandoffAsync(
            Re.Platform.ExternalHandoffRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new Re.Platform.ExternalHandoffResult(true, ProcessId: 7));
        }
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
    public async Task OnlineCheckMarksOnlyARemoteStampNewerThanTheInstalledStamp()
    {
        var (steam, mods) = CreateWorkshop(
            (111, 1000, "author.one", "One"),
            (222, 2000, "author.two", "Two"));
        using var http = new HttpClient(new JsonHandler("""
            { "response": { "publishedfiledetails": [
                { "publishedfileid": "111", "result": 1, "title": "One",
                  "consumer_app_id": 294100, "time_updated": 1100, "file_size": 10 },
                { "publishedfileid": "222", "result": 1, "title": "Two",
                  "consumer_app_id": 294100, "time_updated": 2000, "file_size": 20 }
            ] } }
            """));
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: steam,
            catalog: new RimWorldWorkshopCatalog(http));

        var report = await workshop.CheckAsync(mods, online: true);

        report.CheckedOnline.Should().BeTrue();
        var update = report.Updates.Should().ContainSingle().Subject;
        update.Id.Should().Be(111);
        update.Recorded.Should().Be(1000);
        update.Current.Should().Be(1100);
        update.UpdateAvailable.Should().BeTrue();
    }

    [Fact]
    public async Task OnlineTransportFailureReturnsTheOfflineResultWithAWarning()
    {
        var (steam, mods) = CreateWorkshop((111, 1000, "author.one", "One"));
        var data = _tree.Combine("data");
        using var http = new HttpClient(new ThrowingHandler());
        var workshop = new RimWorldWorkshop(
            data,
            steam: steam,
            catalog: new RimWorldWorkshopCatalog(http));
        workshop.Save(RecordWith(111, "author.one", "One", 900), new TestJournal());

        var report = await workshop.CheckAsync(mods, online: true);

        report.CheckedOnline.Should().BeFalse();
        report.Updates.Should().ContainSingle().Which.Current.Should().Be(1000);
        report.Warnings.Should().Contain(warning =>
            warning.Contains("offline", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OnlineServerErrorReturnsTheOfflineResultWithAWarning()
    {
        var (steam, mods) = CreateWorkshop((111, 1000, "author.one", "One"));
        using var http = new HttpClient(new StatusHandler(
            System.Net.HttpStatusCode.InternalServerError));
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: steam,
            catalog: new RimWorldWorkshopCatalog(http));

        var report = await workshop.CheckAsync(mods, online: true);

        report.CheckedOnline.Should().BeFalse();
        report.Warnings.Should().Contain(warning =>
            warning.Contains("offline", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OfflineCheckNeverSendsARequestAndWarnsAboutUnrecordedItems()
    {
        var (steam, mods) = CreateWorkshop(
            (111, 1000, "author.one", "One"),
            (222, 2000, "author.two", "Two"));
        var handler = new ThrowingHandler();
        using var http = new HttpClient(handler);
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: steam,
            catalog: new RimWorldWorkshopCatalog(http));

        var report = await workshop.CheckAsync(mods, online: false);

        handler.Calls.Should().Be(0);
        report.CheckedOnline.Should().BeFalse();
        report.Updates.Should().BeEmpty();
        report.Warnings.Should().ContainSingle(warning =>
            warning.Contains("not recorded", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyWorkshopMeasuresRecordedItemBytes()
    {
        var (steam, _) = CreateWorkshop((111, 1000, "author.one", "One"));
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            steam: steam,
            isGameRunning: () => false,
            home: _tree.Root);

        var view = workspace.VerifyWorkshop();

        var item = view.Items.Should().ContainSingle().Subject;
        item.ItemId.Should().Be(111);
        item.ExpectedBytes.Should().Be(100);
        item.State.Should().Be(SteamWorkshopIntegrityState.Extra);
        item.ActualBytes.Should().BeGreaterThan(100);
        view.Extra.Should().Be(1);
        view.Complete.Should().Be(0);
    }

    [Fact]
    public async Task OnlineCheckSplitsIdsIntoRequestsOfAtMostOneHundred()
    {
        var (steam, _) = CreateWorkshop();
        var mods = Enumerable.Range(1, 101).Select(StandaloneMod).ToArray();
        var handler = new JsonHandler("""{ "response": { "publishedfiledetails": [] } }""");
        using var http = new HttpClient(handler);
        var workshop = new RimWorldWorkshop(
            _tree.Combine("data"),
            steam: steam,
            catalog: new RimWorldWorkshopCatalog(http));

        var report = await workshop.CheckAsync(mods, online: true);

        handler.Bodies.Should().HaveCount(2);
        handler.Bodies
            .Select(body => body.Split("publishedfileids%5B", StringSplitOptions.None).Length - 1)
            .Should()
            .Equal(100, 1);
        report.CheckedOnline.Should().BeTrue();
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

    private static RimWorldWorkshopRecord RecordWith(
        ulong id,
        string packageId,
        string name,
        long stamp) =>
        new(
            RimWorldWorkshopRecord.CurrentSchemaVersion,
            [new RimWorldWorkshopRecordItem(id, packageId, name, stamp, DateTimeOffset.UnixEpoch)]);

    private (SteamEnvironment Steam, RimWorldMod[] Mods) CreateWorkshop(
        params (ulong Id, long Stamp, string PackageId, string Name)[] items)
    {
        var root = _tree.Combine("steam");
        _tree.Write("steam/steamapps/appmanifest_294100.acf", """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "StateFlags" "4"
                "installdir" "RimWorld"
                "buildid" "123"
            }
            """);

        var manifest = new StringBuilder();
        manifest.AppendLine("\"AppWorkshop\"");
        manifest.AppendLine("{");
        manifest.AppendLine("    \"appid\" \"294100\"");
        if (items.Length > 0)
        {
            manifest.AppendLine("    \"WorkshopItemsInstalled\"");
            manifest.AppendLine("    {");
            foreach (var item in items)
            {
                var id = item.Id.ToString(CultureInfo.InvariantCulture);
                manifest.AppendLine("        \"" + id + "\"");
                manifest.AppendLine("        {");
                manifest.AppendLine("            \"size\" \"100\"");
                manifest.AppendLine("            \"timeupdated\" \""
                    + item.Stamp.ToString(CultureInfo.InvariantCulture) + "\"");
                manifest.AppendLine("            \"manifest\" \"" + id + "\"");
                manifest.AppendLine("        }");
            }
            manifest.AppendLine("    }");
        }
        manifest.AppendLine("}");
        _tree.Write("steam/steamapps/workshop/appworkshop_294100.acf", manifest.ToString());

        var mods = new List<RimWorldMod>();
        foreach (var item in items)
        {
            var id = item.Id.ToString(CultureInfo.InvariantCulture);
            var prefix = "steam/steamapps/workshop/content/294100/" + id;
            _tree.Write(prefix + "/About/About.xml", TestTree.AboutXml(item.PackageId, item.Name));
            _tree.Write(prefix + "/PublishedFileId.txt", id);
            mods.Add(new RimWorldMod(
                item.Name,
                "Test",
                item.PackageId,
                "1.0",
                [],
                [],
                [],
                [],
                [],
                [],
                [],
                RimWorldModSource.Workshop,
                _tree.Combine("steam", "steamapps", "workshop", "content", "294100", id),
                item.Id));
        }

        var steam = SteamEnvironment.Discover(
            [RimWorldWorkshopCatalog.AppId],
            new SteamDiscoveryOptions(Root: root, Home: _tree.Root));
        return (
            steam ?? throw new InvalidOperationException("Steam discovery failed."),
            [.. mods]);
    }

    private RimWorldMod StandaloneMod(int id) =>
        new(
            "Mod " + id.ToString(CultureInfo.InvariantCulture),
            "Test",
            "author.mod" + id.ToString(CultureInfo.InvariantCulture),
            "1.0",
            [],
            [],
            [],
            [],
            [],
            [],
            [],
            RimWorldModSource.Workshop,
            _tree.Combine("mods", id.ToString(CultureInfo.InvariantCulture)),
            (ulong)id);

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new TaskCanceledException("timed out");
    }

    private sealed class CollectionHandler(string json, System.Net.HttpStatusCode status =
        System.Net.HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            });
    }

    private sealed class JsonHandler(string json, Action<string>? body = null)
        : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                var text = await request.Content.ReadAsStringAsync(cancellationToken);
                Bodies.Add(text);
                body?.Invoke(text);
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromException<HttpResponseMessage>(
                new HttpRequestException("network unavailable"));
        }
    }

    private sealed class StatusHandler(System.Net.HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("unavailable"),
            });
    }
}
