using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Tests.Instances;
using ReLib.Mods.Abstractions.Models;
using ReLib.Mods.Abstractions.Providers;

namespace Re.Eco.Minecraft.Tests.Mods;

public sealed class InstanceModSearchServiceTests
{
    [Fact]
    public async Task FabricSearchUsesTheDurableInstanceCompatibilityAndDoesNotMutateIt()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance(
            "fabric-main", "Fabric", "1.20.1", MinecraftLoader.Fabric("0.15.11")));
        var writesBeforeSearch = store.SetCount;
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), [provider]);

        var results = await service.SearchAsync("fabric-main", "performance");

        results.Should().ContainSingle().Which.Should().Be(
            new ModSearchHit("modrinth", "sodium", "Sodium", "Renderer optimization"));
        provider.Calls.Should().ContainSingle().Which.Should()
            .Be(("performance", "1.20.1", "fabric"));
        store.SetCount.Should().Be(writesBeforeSearch);
    }

    [Fact]
    public async Task ResultsFanOutAcrossEveryProviderInOrder()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance(
            "forge-main", "Forge", "1.20.1", MinecraftLoader.Forge("47.2.0")));
        var modrinth = new FakeSearchProvider("modrinth",
            [new("modrinth", "jei", "JEI-mr", "recipes")]);
        var curseforge = new FakeSearchProvider("curseforge",
            [new("curseforge", "238222", "JEI-cf", "recipes")]);
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), [modrinth, curseforge]);

        var results = await service.SearchAsync("forge-main", "recipes");

        results.Should().Equal(
            new ModSearchHit("modrinth", "jei", "JEI-mr", "recipes"),
            new ModSearchHit("curseforge", "238222", "JEI-cf", "recipes"));
        modrinth.Calls.Should().ContainSingle().Which.Should().Be(("recipes", "1.20.1", "forge"));
        curseforge.Calls.Should().ContainSingle().Which.Should().Be(("recipes", "1.20.1", "forge"));
    }

    [Fact]
    public async Task AFailingProviderIsSkippedSoTheOthersStillAnswer()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance(
            "quilt-main", "Quilt", "1.20.1", MinecraftLoader.Quilt("0.26.0")));
        var down = new ThrowingSearchProvider("curseforge");
        var up = new FakeSearchProvider("modrinth",
            [new("modrinth", "sodium", "Sodium", "renderer")]);
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), [down, up]);

        var results = await service.SearchAsync("quilt-main", "renderer");

        results.Should().ContainSingle().Which.Should().Be(
            new ModSearchHit("modrinth", "sodium", "Sodium", "renderer"));
        up.Calls.Should().ContainSingle().Which.Should().Be(("renderer", "1.20.1", "quilt"));
    }

    [Theory]
    [InlineData("Forge", "net.minecraftforge", "47.2.0", "forge")]
    [InlineData("NeoForge", "net.neoforged", "20.4.251", "neoforge")]
    [InlineData("Quilt", "org.quiltmc.quilt-loader", "0.26.0", "quilt")]
    public async Task EveryPinnedLoaderMapsToItsSearchFacet(
        string name, string uid, string version, string facet)
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var loader = uid switch
        {
            "net.minecraftforge" => MinecraftLoader.Forge(version),
            "net.neoforged" => MinecraftLoader.NeoForge(version),
            _ => MinecraftLoader.Quilt(version),
        };
        await registry.CreateAsync(new CreateMinecraftInstance(
            "inst", name, "1.20.1", loader));
        var provider = new FakeSearchProvider("modrinth",
            [new("modrinth", "x", "X", "y")]);
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), [provider]);

        await service.SearchAsync("inst", "q");

        provider.Calls.Should().ContainSingle().Which.Loader.Should().Be(facet);
    }

    [Fact]
    public async Task VanillaSearchIsExplicitlyUnsupportedBeforeTheProviderIsCalled()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("vanilla", "Vanilla", "1.21"));
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(registry), [provider]);

        var act = () => service.SearchAsync("vanilla", "maps");

        await act.Should().ThrowAsync<ModSearchUnsupportedException>()
            .WithMessage("*Vanilla*cannot prove Vanilla compatibility*");
        provider.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationStopsBeforeInstanceResolutionOrProviderAccess()
    {
        var store = new MemoryStore();
        var provider = new FakeSearchProvider();
        var service = new InstanceModSearchService(
            new MinecraftInstanceResolver(new MinecraftInstanceRegistry(store)), [provider]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var act = () => service.SearchAsync("missing", "query", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        provider.Calls.Should().BeEmpty();
        store.SetCount.Should().Be(0);
    }

    [Fact]
    public async Task ReLibAdapterForwardsCompatibilityCancellationAndReturnsMetadataOnlyProjection()
    {
        var reLib = new FakeReLibProvider();
        using var http = new HttpClient();
        var adapter = new ReLibModrinthSearchProvider(reLib, http);
        using var cancellation = new CancellationTokenSource();

        var results = await adapter.SearchAsync(
            "optimization", "1.20.1", "fabric", cancellation.Token);

        reLib.Searches.Should().ContainSingle().Which.Should()
            .Be(("optimization", 20, 0, "1.20.1", "fabric"));
        reLib.LastCancellationToken.Should().Be(cancellation.Token);
        results.Should().Equal(new ModSearchHit(
            "modrinth", "sodium", "Sodium", "Renderer optimization")
        {
            Author = "author",
            Downloads = 42,
            ProjectUrl = "https://modrinth.com/project/sodium",
        });
        typeof(ModSearchHit).GetProperties().Select(property => property.Name).Should()
            .Equal("Provider", "ProjectId", "Title", "Summary", "Author", "Downloads", "ProjectUrl");
    }

    private sealed class FakeSearchProvider(
        string provider = "modrinth",
        IReadOnlyList<ModSearchHit>? results = null) : IModSearchProvider
    {
        private readonly IReadOnlyList<ModSearchHit> _results =
            results ?? [new("modrinth", "sodium", "Sodium", "Renderer optimization")];

        public string Provider => provider;
        public List<(string Query, string MinecraftVersion, string Loader)> Calls { get; } = [];

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query,
            string minecraftVersion,
            string loader,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Calls.Add((query, minecraftVersion, loader));
            return Task.FromResult(_results);
        }
    }

    private sealed class ThrowingSearchProvider(string provider) : IModSearchProvider
    {
        public string Provider => provider;

        public Task<IReadOnlyList<ModSearchHit>> SearchAsync(
            string query, string minecraftVersion, string loader, CancellationToken ct = default) =>
            throw new HttpRequestException("provider unreachable");
    }

    private sealed class FakeReLibProvider : IModProvider
    {
        public ModSource Source => ModSource.Modrinth;
        public List<(string Query, int Limit, int Offset, string? MinecraftVersion, string? Loader)>
            Searches { get; } = [];
        public CancellationToken LastCancellationToken { get; private set; }

        public Task<IReadOnlyList<ModSearchResult>> SearchAsync(
            string query, int limit = 20, int offset = 0, string? mcVersion = null,
            string? loader = null, CancellationToken ct = default)
        {
            LastCancellationToken = ct;
            Searches.Add((query, limit, offset, mcVersion, loader));
            return Task.FromResult<IReadOnlyList<ModSearchResult>>(
                [new()
                {
                    ProjectId = "sodium",
                    Name = "Sodium",
                    Description = "Renderer optimization",
                    Author = "author",
                    Source = ModSource.Modrinth,
                    LatestVersion = "0.5.8",
                    LatestVersionId = "version-id",
                    Downloads = 42,
                    Categories = ["fabric"],
                }]);
        }

        public Task<Mod?> GetLatestVersionAsync(
            string projectId, string mcVersion, string? loader,
            CancellationToken ct = default) => throw Unexpected();

        public Task<IReadOnlyList<ModVersionCandidate>> GetVersionsAsync(
            string projectId, CancellationToken ct = default) => throw Unexpected();

        public Task<Mod?> GetFileAsync(
            string projectId, string fileId, CancellationToken ct = default) => throw Unexpected();

        public Task<Stream> OpenDownloadStreamAsync(
            Mod mod, CancellationToken ct = default) => throw Unexpected();

        public Task<bool?> CheckForUpdateAsync(
            Mod mod, CancellationToken ct = default) => throw Unexpected();

        private static InvalidOperationException Unexpected() =>
            new("Search must not resolve versions, dependencies, sizes, or downloads.");
    }
}
