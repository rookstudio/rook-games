using System.IO.Compression;
using System.Net;
using System.Net.Http;
using FluentAssertions;
using Re.Eco.Drg;
using Re.Product;

namespace Re.Module.Drg.Tests;

/// <summary>Content updates act on the profile the contract names, never on whichever profile the
/// module happens to have active.</summary>
public sealed class DrgUpdateScopingTests
{
    private const string Alpha = "https://mod.io/g/drg/m/alpha";
    private const string Beta = "https://mod.io/g/drg/m/beta";
    private const string AlphaApi = "https://mod.io/v1/games/@drg/mods/@alpha";
    private const string BetaApi = "https://mod.io/v1/games/@drg/mods/@beta";
    private const string BetaDownload = "https://cdn.test/beta.zip";

    [Fact]
    public async Task CheckNamesTheRequestedProfileAndReadsNoOther()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        MapAlpha(fixture, fileId: 2);
        MapBeta(fixture, fileId: 5, version: "1.0", size: 3, download: null);
        var (profiles, update) = Create(fixture);

        var other = await update.CheckAsync("other");

        other.InstanceId.Should().Be("other");
        other.Available.Should().BeFalse();
        other.Changes.Should().BeEmpty();
        other.Summary.Should().Contain("'other'");
        var requested = fixture.Http.Requests
            .Select(request => request.RequestUri!.ToString())
            .ToArray();
        requested.Should().Contain(BetaApi);
        requested.Should().NotContain(AlphaApi);
        profiles.ActiveName.Should().Be("default");

        var active = await update.CheckAsync(null);

        active.InstanceId.Should().Be("default");
        active.Available.Should().BeTrue();
        active.Changes.Should().ContainSingle(change => change.Contains("1 -> 2"));
    }

    [Fact]
    public async Task ApplyRefreshesOnlyTheRequestedNonActiveProfile()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var pak = ZipOfPak(fixture.CreatePak("Beta.pak"));
        MapAlpha(fixture, fileId: 2);
        MapBeta(fixture, fileId: 6, version: "2.0", size: pak.Length, download: BetaDownload);
        fixture.Http.Map(
            request => request.RequestUri!.ToString() == BetaDownload,
            _ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pak),
            });
        var (profiles, update) = Create(fixture);

        var result = await update.ApplyAsync(
            new ContentUpdateApplyRequest(DrgGameStatus.EcosystemId, "other", Confirmed: true));

        result.InstanceId.Should().Be("other");
        result.Updated.Should().BeTrue();
        result.Summary.Should().Contain("still belongs to the active profile");
        profiles.Read("other").Mods.Should().ContainSingle(mod => mod.ModIoFileId == 6);
        profiles.Read("default").Mods.Should().ContainSingle(mod => mod.ModIoFileId == 1);
        profiles.ActiveName.Should().Be("default");
    }

    [Fact]
    public async Task AnUnknownInstanceIsRefusedInsteadOfFallingBackToActive()
    {
        await using var fixture = await DrgModuleFixture.StartAsync(steam: false);
        var (_, update) = Create(fixture);

        var check = () => update.CheckAsync("missing");

        var refusal = await check.Should().ThrowAsync<ContentUpdateException>();
        refusal.Which.Code.Should().Be(ContentUpdateErrorCodes.NoInstance);
        fixture.Http.Requests.Should().BeEmpty();
    }

    private static (DrgProfiles Profiles, DrgContentUpdateGame Update) Create(
        DrgModuleFixture fixture)
    {
        var layout = DrgLayout.Create(Path.Combine(fixture.Paths.Data, "drg"), null);
        var profiles = new DrgProfiles(layout);
        profiles.Create("default");
        profiles.Create("other");
        profiles.Save(With(profiles.Read("default"), Mod("Alpha", 100, 1, Alpha)));
        profiles.Save(With(profiles.Read("other"), Mod("Beta", 200, 5, Beta)));
        profiles.Use("default");
        var http = new HttpClient(fixture.Http);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout, codec: TestPakCodec.Instance), http, () => false);
        return (profiles, new DrgContentUpdateGame(mods, profiles));
    }

    private static DrgProfileDocument With(DrgProfileDocument document, DrgProfileMod mod) =>
        document with { Mods = [.. document.Mods, mod] };

    private static DrgProfileMod Mod(string name, long modId, long fileId, string url) =>
        new(
            name,
            true,
            new string('a', 64),
            3,
            url,
            url,
            "1.0",
            "../../../",
            [],
            [],
            DateTimeOffset.UtcNow,
            modId,
            fileId,
            "1.0",
            []);

    private static void MapAlpha(DrgModuleFixture fixture, long fileId) =>
        fixture.Http.Map(
            AlphaApi,
            Metadata("alpha", "Alpha", 100, fileId, "2.0", 3, download: null));

    private static void MapBeta(
        DrgModuleFixture fixture,
        long fileId,
        string version,
        long size,
        string? download) =>
        fixture.Http.Map(
            BetaApi,
            Metadata("beta", "Beta", 200, fileId, version, size, download));

    private static string Metadata(
        string nameId,
        string name,
        long modId,
        long fileId,
        string version,
        long size,
        string? download) =>
        $$"""
        {
          "id": {{modId}},
          "name": "{{name}}",
          "name_id": "{{nameId}}",
          "dependencies": false,
          "modfile": {
            "id": {{fileId}},
            "filename": "{{nameId}}.zip",
            "filesize": {{size}},
            "version": "{{version}}",
            "download": { "binary_url": "{{download ?? "https://cdn.test/" + nameId + ".zip"}}" }
          }
        }
        """;

    private static byte[] ZipOfPak(string pakPath)
    {
        var zip = Path.Combine(Path.GetDirectoryName(pakPath)!, "beta.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(pakPath, Path.GetFileName(pakPath));
        return File.ReadAllBytes(zip);
    }
}
