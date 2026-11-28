using FluentAssertions;
using Re.Eco.Minecraft.Catalog;
using Re.Testing;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Catalog;

public sealed class MinecraftVersionCatalogRefreshTests : IDisposable
{
    private readonly string _cacheDir = Path.Combine(
        Path.GetTempPath(), "relx-refresh-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task RefreshReadsTheSourceAndDropsTheStaleIndexTheEngineRevalidatesAgainst()
    {
        Directory.CreateDirectory(_cacheDir);
        var indexFile = Path.Combine(_cacheDir, "index.json");
        await File.WriteAllTextAsync(indexFile, "[stale index the engine would still serve]");
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Minecraft, "1.20.1"),
            Reference(WellKnownUids.Minecraft, "1.21.1"),
        ]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var result = await catalog.RefreshAsync();

        source.IndexReads.Should().Be(1, "a refresh proves the source is reachable, live");
        result.VersionCount.Should().Be(2);
        result.IndexCacheCleared.Should().BeTrue();
        File.Exists(indexFile).Should().BeFalse(
            "the next install or launch must revalidate rather than serve the stale index");
    }

    [Fact]
    public async Task RefreshReportsNoClearWhenNoIndexCacheExistsYet()
    {
        Directory.CreateDirectory(_cacheDir);
        var source = new CatalogTestSource([Reference(WellKnownUids.Minecraft, "1.20.1")]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var result = await catalog.RefreshAsync();

        result.VersionCount.Should().Be(1);
        result.IndexCacheCleared.Should().BeFalse();
    }

    [Fact]
    public async Task AnUnreachableSourceFailsTheRefreshBeforeTheCachedIndexIsTouched()
    {
        Directory.CreateDirectory(_cacheDir);
        var indexFile = Path.Combine(_cacheDir, "index.json");
        await File.WriteAllTextAsync(indexFile, "[the offline launch still needs this]");
        var source = new CatalogTestSource(failure: new HttpRequestException("no network"));
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var act = () => catalog.RefreshAsync();

        await act.Should().ThrowAsync<HttpRequestException>();
        File.Exists(indexFile).Should().BeTrue(
            "a failed refresh must leave an installed instance launchable offline");
    }

    [Fact]
    public async Task RefreshStoresTheGovernedCatalogAndAListingReadsItWithoutTouchingTheSource()
    {
        Directory.CreateDirectory(_cacheDir);
        var source = new CatalogTestSource([
            Reference(WellKnownUids.Minecraft, "1.20.1"),
            Loader(WellKnownUids.Fabric, "0.16.0", "1.20.1"),
        ]);
        var registry = new MinecraftCatalogRegistry(new InMemoryStore());
        var catalog = new MinecraftVersionCatalog(
            new MinecraftCatalog(source), _cacheDir, registry);

        var refresh = await catalog.RefreshAsync();
        var versions = await catalog.ListVersionsAsync();
        var loaders = await catalog.ListLoadersAsync("1.20.1");

        refresh.CatalogStored.Should().BeTrue();
        refresh.RefreshedUtc.Should().NotBeNullOrWhiteSpace();
        source.IndexReads.Should().Be(1,
            "the refresh reads the source once, and both listings then replay the governed catalog");
        versions.Select(v => v.Version).Should().Equal("1.20.1");
        loaders.Select(l => l.Version).Should().Equal("0.16.0");
    }

    [Fact]
    public async Task AGovernedCatalogSurvivesReconstructionAndListsWithNoSourceRead()
    {
        Directory.CreateDirectory(_cacheDir);
        var store = new InMemoryStore();
        var source = new CatalogTestSource([Reference(WellKnownUids.Minecraft, "1.21.1")]);
        await new MinecraftVersionCatalog(
            new MinecraftCatalog(source), _cacheDir, new MinecraftCatalogRegistry(store))
            .RefreshAsync();

        // A fresh source that would report nothing proves the second catalog reads durable state, not
        // the source: the governed catalog outlives the object that fetched it.
        var offline = new CatalogTestSource([]);
        var reopened = new MinecraftVersionCatalog(
            new MinecraftCatalog(offline), _cacheDir, new MinecraftCatalogRegistry(store));

        var versions = await reopened.ListVersionsAsync();

        offline.IndexReads.Should().Be(0, "a governed listing must not reach the source");
        versions.Select(v => v.Version).Should().Equal("1.21.1");
    }

    [Fact]
    public async Task RefreshRepublishesTheCatalogSoAListingReflectsANewlyPublishedVersion()
    {
        Directory.CreateDirectory(_cacheDir);
        var store = new InMemoryStore();
        var registry = new MinecraftCatalogRegistry(store);
        var source = new MutableCatalogSource([Reference(WellKnownUids.Minecraft, "1.20.1")]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir, registry);

        await catalog.RefreshAsync();
        var before = await catalog.ListVersionsAsync();

        source.Index = [
            Reference(WellKnownUids.Minecraft, "1.21.1"),
            Reference(WellKnownUids.Minecraft, "1.20.1"),
        ];
        await catalog.RefreshAsync();
        var after = await catalog.ListVersionsAsync();

        before.Select(v => v.Version).Should().Equal("1.20.1");
        after.Select(v => v.Version).Should().Equal("1.21.1", "1.20.1");
    }

    [Fact]
    public async Task WithoutAStoreRefreshDoesNotClaimToGovernAndListingStaysLive()
    {
        Directory.CreateDirectory(_cacheDir);
        var source = new CatalogTestSource([Reference(WellKnownUids.Minecraft, "1.20.1")]);
        var catalog = new MinecraftVersionCatalog(new MinecraftCatalog(source), _cacheDir);

        var refresh = await catalog.RefreshAsync();
        await catalog.ListVersionsAsync();

        refresh.CatalogStored.Should().BeFalse();
        refresh.RefreshedUtc.Should().BeNull();
        source.IndexReads.Should().Be(2, "with no store, refresh and the listing each read the source");
    }

    private static MetaComponentRef Reference(string uid, string version) => new()
    {
        Uid = uid,
        Version = version,
        Name = version,
        Kind = ComponentKind.Game,
    };

    private static MetaComponentRef Loader(string uid, string version, string mcVersion) => new()
    {
        Uid = uid,
        Version = version,
        Name = version,
        Kind = ComponentKind.Loader,
        McVersion = mcVersion,
    };

    private sealed class MutableCatalogSource(IReadOnlyList<MetaComponentRef> index) : IMetaSource
    {
        public IReadOnlyList<MetaComponentRef> Index { get; set; } = index;

        public Task<IReadOnlyList<MetaComponentRef>> GetIndexAsync(CancellationToken ct = default) =>
            Task.FromResult(Index);

        public Task<MetaComponent?> GetComponentAsync(
            string uid, string version, CancellationToken ct = default) =>
            Task.FromResult<MetaComponent?>(null);
    }

    public void Dispose()
    {
        try { Directory.Delete(_cacheDir, recursive: true); }
        catch (DirectoryNotFoundException) { /* never created */ }
    }
}
