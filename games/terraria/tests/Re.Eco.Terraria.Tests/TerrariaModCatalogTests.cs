using System.Net;
using System.Text;
using FluentAssertions;

namespace Re.Eco.Terraria.Tests;

public sealed class TerrariaModCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-terraria-catalog", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task SearchFiltersAnIncompatibleTModLoaderVersionWithAWarning()
    {
        var catalog = Catalog(new StaticHandler(CatalogJson("2.2.4")));

        var matching = await catalog.SearchCompatibleAsync("Calamity", 20, "2.2.4", default);
        var incompatible = await catalog.SearchCompatibleAsync("Calamity", 20, "1.4.4.9", default);

        matching.Mods.Should().ContainSingle().Which.InternalName.Should().Be("CalamityMod");
        matching.Warnings.Should().BeEmpty();
        incompatible.Mods.Should().BeEmpty();
        incompatible.Warnings.Should().ContainSingle()
            .Which.Should().Contain("target tModLoader 2.2.4");
    }

    [Fact]
    public async Task TheRecordedMirrorSchemaMapsModAndLoaderVersionsToTheRealFields()
    {
        // Recorded from https://tmlapis.le0n.dev/1.4/mod/2562953970: the mirror's `mod_version`
        // holds the tModLoader build (versionsummary's first half) and `tmodloader_version` holds
        // the mod's own version. Reading the labels as their names suggests inverts both.
        var recorded = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "tmlapis-1.4-betterzoom.json"));
        var catalog = Catalog(new StaticHandler("[" + recorded + "]"));

        var result = await catalog.AllWithMetadataAsync(default);

        var mod = result.Mods.Should().ContainSingle().Subject;
        mod.InternalName.Should().Be("BetterZoom");
        mod.Version.Should().Be("5.3.0");
        mod.Version.Should().NotBe("2026.6.3.4");
        mod.Versions.Should().Contain(new TerrariaCatalogVersion("5.3.0", "2026.6.3.4"));
        TerrariaModCatalog.IsCompatible(mod, "2026.6.3.4").Should().BeTrue();
        TerrariaModCatalog.IsCompatible(mod, "2023.1.0").Should().BeFalse(
            "2023.1 is the transitional 1.4.4 stream, not the 1.4.4 release stream");
    }

    [Fact]
    public async Task AnItemWithoutVersionMetadataIsKeptWithAWarningOnlyWhenItCannotBeJudged()
    {
        var catalog = Catalog(new StaticHandler(CatalogJson(loaderVersion: null)));

        var result = await catalog.SearchCompatibleAsync("Calamity", 20, "2.2.4", default);

        result.Mods.Should().ContainSingle();
        result.Warnings.Should().BeEmpty("unknown metadata is not incompatible");
    }

    [Fact]
    public async Task ARefreshedListIsLabeledAsNetworkThenCache()
    {
        var catalog = Catalog(new StaticHandler(CatalogJson("2.2.4")));

        var first = await catalog.AllWithMetadataAsync(default);
        var second = await catalog.AllWithMetadataAsync(default);

        first.Source.Should().Be("network");
        first.Stale.Should().BeFalse();
        first.FetchedAt.Should().NotBeNull();
        second.Source.Should().Be("cache");
        second.Mods.Should().ContainSingle();
    }

    [Fact]
    public async Task AFailedRefreshServesTheStaleCacheAndNamesTheFallback()
    {
        var cache = Path.Combine(_root, "cache");
        Directory.CreateDirectory(cache);
        var file = Path.Combine(cache, "mods.json");
        await File.WriteAllTextAsync(file, CatalogJson("2.2.4"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        var catalog = Catalog(new ThrowingHandler());

        var result = await catalog.AllWithMetadataAsync(default);

        result.Source.Should().Be("cache");
        result.Stale.Should().BeTrue();
        result.Mods.Should().ContainSingle();
        result.Warnings.Should().ContainSingle().Which.Should().Contain("using the previous cache");
    }

    private TerrariaModCatalog Catalog(HttpMessageHandler handler) =>
        new(new HttpClient(handler), Path.Combine(_root, "cache"));

    private static string CatalogJson(string? loaderVersion) =>
        loaderVersion is null
            ? """
              [
                {
                  "mod_id": 1001,
                  "internal_name": "CalamityMod",
                  "display_name": "Calamity Mod",
                  "mod_references": ""
                }
              ]
              """
            : $$"""
              [
                {
                  "mod_id": 1001,
                  "internal_name": "CalamityMod",
                  "display_name": "Calamity Mod",
                  "mod_references": "",
                  "versions": [
                    { "mod_version": "{{loaderVersion}}", "tmodloader_version": "2.0.0" }
                  ]
                }
              ]
              """;

    private sealed class StaticHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException("offline");
    }
}
