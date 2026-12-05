using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using FluentAssertions;
using UAssetAPI;

namespace Re.Eco.Drg.Tests;

public sealed class DrgModIoTests
{
    private const string MainJson = """
        {
          "id": 2500275,
          "name": "Russian Dub for MC/Dwarves",
          "name_id": "russian-dub-for-mcdwarves",
          "dependencies": true,
          "modfile": {
            "id": 5435864,
            "filename": "sf_rudub.zip",
            "filesize": 269035263,
            "download": { "binary_url": "https://cdn.test/dub.zip" }
          }
        }
        """;

    private const string DependenciesJson = """
        {
          "data": [
            {
              "id": 1792770,
              "name": "Mod Hub",
              "name_id": "mod-hub",
              "dependencies": false,
              "modfile": {
                "id": 4904179,
                "filename": "modhub.zip",
                "filesize": 1761855,
                "download": { "binary_url": "https://cdn.test/modhub.zip" }
              }
            }
          ]
        }
        """;

    private const string PinnedJson = """
        {
          "id": 999,
          "filename": "pinned.zip",
          "filesize": 100,
          "download": { "binary_url": "https://cdn.test/pinned.zip" }
        }
        """;

    [Theory]
    [InlineData("https://mod.io/g/drg/m/mod-hub", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/m/mod-hub/", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("mod.io/g/drg/m/mod-hub", "mod-hub", null, null,
        "https://mod.io/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/m/some-mod#description", "some-mod", null, null,
        "https://mod.io/g/drg/m/some-mod")]
    [InlineData("https://mod.io/g/drg/m/some-mod#2500275", "some-mod", 2500275L, null,
        "https://mod.io/g/drg/m/some-mod")]
    [InlineData("https://mod.io/g/drg/m/some-mod#2500275/5435864", "some-mod", 2500275L,
        5435864L, "https://mod.io/g/drg/m/some-mod#2500275/5435864")]
    public void ParsesDrgCatalogueLinks(
        string value,
        string nameId,
        long? modId,
        long? fileId,
        string pageUrl)
    {
        DrgModIoLink.TryParse(value, out var link).Should().BeTrue();
        link.NameId.Should().Be(nameId);
        link.ModId.Should().Be(modId);
        link.FileId.Should().Be(fileId);
        link.PageUrl.Should().Be(pageUrl);
    }

    [Theory]
    [InlineData("https://mod.io/g/valheim/m/mod-hub")]
    [InlineData("https://example.com/g/drg/m/mod-hub")]
    [InlineData("https://mod.io/g/drg/")]
    [InlineData("ftp://mod.io/g/drg/m/mod-hub")]
    public void RejectsForeignOrMalformedLinks(string value) =>
        DrgModIoLink.TryParse(value, out _).Should().BeFalse();

    [Fact]
    public async Task LinkAddsTheModAndItsDependencies()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync(
            [new DrgModSource("https://mod.io/g/drg/m/russian-dub-for-mcdwarves")],
            true,
            CancellationToken.None);

        added.Added.Select(mod => mod.Name)
            .Should().Equal("Russian Dub for MC Dwarves", "Mod Hub");
        added.Added[0].Url.Should().Be("https://mod.io/g/drg/m/russian-dub-for-mcdwarves");
        added.Added[1].Source.Should().Be("https://mod.io/g/drg/m/mod-hub");
        added.Added.Should().OnlyContain(mod => mod.Enabled);
        mods.List().Mods.Should().HaveCount(2);
        Directory.EnumerateFileSystemEntries(layout.CacheRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingDependencyIsSkippedWithAWarning()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using var http = new HttpClient(new ModIoHandler(dub, hub));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();
        await mods.AddAsync(
            [new DrgModSource(Path.Combine(temp.Path, "ModHub.pak"), "Mod Hub")],
            false,
            CancellationToken.None);

        var added = await mods.AddAsync(
            [new DrgModSource("https://mod.io/g/drg/m/russian-dub-for-mcdwarves")],
            true,
            CancellationToken.None);

        added.Added.Should().ContainSingle(mod => mod.Name == "Russian Dub for MC Dwarves");
        added.Warnings.Should().Contain(warning =>
            warning.Contains("already in profile", StringComparison.Ordinal));
        mods.List().Mods.Should().HaveCount(2);
    }

    [Fact]
    public async Task PinnedFileFragmentSelectsThatFile()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var dub = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        var pinned = ZipOfPak(temp.Path, "Pinned.pak", "pinned.zip");
        var handler = new ModIoHandler(dub, hub, pinned);
        using var http = new HttpClient(handler);
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        var added = await mods.AddAsync(
            [new DrgModSource(
                "https://mod.io/g/drg/m/russian-dub-for-mcdwarves#2500275/999")],
            true,
            CancellationToken.None);

        var entry = added.Added[0];
        entry.Url.Should().Be(
            "https://mod.io/g/drg/m/russian-dub-for-mcdwarves#2500275/999");
        entry.Sha256.Should().Be(DrgPak.Inspect(Path.Combine(temp.Path, "Pinned.pak")).Sha256);
        handler.Requests.Should().Contain("https://mod.io/v1/games/@drg/mods/2500275/files/999");
        handler.Requests.Should().NotContain("https://cdn.test/dub.zip");
    }

    [Fact]
    public async Task UpdateResolvesTheStoredModIoLinkAgain()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        var first = ZipOfPak(temp.Path, "Dub.pak", "dub.zip");
        var hub = ZipOfPak(temp.Path, "ModHub.pak", "modhub.zip");
        using (var http = new HttpClient(new ModIoHandler(first, hub)))
        {
            var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
            profiles.EnsureDefaultActive();
            await mods.AddAsync(
                [new DrgModSource("https://mod.io/g/drg/m/russian-dub-for-mcdwarves")],
                true,
                CancellationToken.None);
        }

        var replacement = ZipOfPak(temp.Path, "DubV2.pak", "dubv2.zip");
        using var http2 = new HttpClient(new ModIoHandler(replacement, hub));
        var updating = new DrgMods(layout, profiles, new DrgIntegrator(layout), http2, () => false);
        var refreshed = await updating.RefreshAsync(
            ["Russian Dub for MC Dwarves"], true, CancellationToken.None);

        refreshed.Added.Should().ContainSingle(mod => mod.Name == "Russian Dub for MC Dwarves");
        refreshed.Added[0].Sha256.Should()
            .Be(DrgPak.Inspect(Path.Combine(temp.Path, "DubV2.pak")).Sha256);
        updating.List().Mods.Should().HaveCount(2);
    }

    [Fact]
    public async Task LinkNeedsNetworkConsent()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        using var http = new HttpClient(new ModIoHandler([], []));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> add = () => mods.AddAsync(
            [new DrgModSource("https://mod.io/g/drg/m/mod-hub")],
            false,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*--allow-network*");
    }

    [Fact]
    public async Task OtherModIoGamesAreRejected()
    {
        using var temp = new TempDirectory();
        var layout = DrgLayout.Create(temp.Path, null);
        var profiles = new DrgProfiles(layout);
        using var http = new HttpClient(new ModIoHandler([], []));
        var mods = new DrgMods(layout, profiles, new DrgIntegrator(layout), http, () => false);
        profiles.EnsureDefaultActive();

        Func<Task> add = () => mods.AddAsync(
            [new DrgModSource("https://mod.io/g/valheim/m/mods")],
            true,
            CancellationToken.None);

        await add.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Deep Rock*");
    }

    private static byte[] ZipOfPak(string directory, string pakName, string zipName)
    {
        var path = Path.Combine(directory, pakName);
        using (var stream = File.Create(path))
        {
            var writer = new PakBuilder()
                .Compression([PakCompression.Zlib])
                .Writer(stream, PakVersion.V11, "../../../");
            writer.WriteFile(
                "FSD/Content/Test/" + Path.GetFileNameWithoutExtension(pakName) + ".uasset",
                [1, 2, 3]);
            writer.WriteIndex();
        }
        var zip = Path.Combine(directory, zipName);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntryFromFile(path, pakName);
        return File.ReadAllBytes(zip);
    }

    private sealed class ModIoHandler(byte[] dub, byte[] hub, byte[]? pinned = null)
        : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            Requests.Add(url);
            return Task.FromResult(url switch
            {
                "https://mod.io/v1/games/@drg/mods/@russian-dub-for-mcdwarves" => Json(MainJson),
                "https://mod.io/v1/games/@drg/mods/2500275/dependencies?_limit=100" =>
                    Json(DependenciesJson),
                "https://mod.io/v1/games/@drg/mods/2500275/files/999" => Json(PinnedJson),
                "https://cdn.test/dub.zip" => Bytes(dub),
                "https://cdn.test/modhub.zip" => Bytes(hub),
                "https://cdn.test/pinned.zip" when pinned is not null => Bytes(pinned),
                _ => NotFound(),
            });
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        private static HttpResponseMessage Bytes(byte[] content) => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        };

        private static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
    }
}
