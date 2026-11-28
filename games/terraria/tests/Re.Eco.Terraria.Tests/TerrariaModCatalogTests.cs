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
        $$"""
        [
          {
            "mod_id": 1001,
            "internal_name": "CalamityMod",
            "display_name": "Calamity Mod",
            "mod_references": "",
            "versions": [
              { "mod_version": "2.0.0", "tmodloader_version": "{{loaderVersion ?? "2.2.4"}}" }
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
