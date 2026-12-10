using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Catalog;
using Re.Eco.Minecraft.Instances;
using Re.Product;
using Re.Testing;
using ReLib.Meta.Abstractions;

namespace Re.Module.Minecraft.Tests;

public sealed class MinecraftGameVersionsTests
{
    [Fact]
    public async Task ListsCatalogVersionsAndMarksTheInstalledOne()
    {
        var store = new InMemoryStore();
        var instance = await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("test", "Test", "1.21.1"));
        var catalog = new FakeCatalog
        {
            Versions =
            [
                new MinecraftVersionInfo("1.21.1", "1.21.1", "release", null, true, true),
                new MinecraftVersionInfo("24w14a", "24w14a", "snapshot", null, false, true),
            ],
        };
        var versions = new MinecraftGameVersions(() => store, () => catalog);

        var rows = await versions.ListAsync(instance.Id);

        rows.Should().HaveCount(2);
        rows.Should().Contain(row => row.Version == "1.21.1"
            && row.Installed
            && row.Channel == "release"
            && row.Source == "catalog");
        rows.Should().Contain(row => row.Version == "24w14a"
            && !row.Installed
            && row.Channel == "snapshot");
    }

    [Fact]
    public async Task NarrowsToTheLoadersCompatibilityAndKeepsAMissingInstalledRow()
    {
        var store = new InMemoryStore();
        var loader = new MinecraftLoader(WellKnownUids.Fabric, "0.16.5");
        var instance = await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("test", "Test", "1.20.1", loader));
        var catalog = new FakeCatalog
        {
            Versions =
            [
                new MinecraftVersionInfo("1.21.1", "1.21.1", "release", null, true, true),
                new MinecraftVersionInfo("1.20.1", "1.20.1", "release", null, true, true),
            ],
            Compatible = ["1.21.1"],
        };
        var versions = new MinecraftGameVersions(() => store, () => catalog);

        var rows = await versions.ListAsync(instance.Id);

        var row = rows.Should()
            .ContainSingle(candidate => candidate.Version == "1.21.1" && !candidate.Installed)
            .Subject;
        row.Notes.Should().ContainSingle().Which.Should().Contain("Fabric 0.16.5");
        rows.Should().Contain(row => row.Version == "1.20.1"
            && row.Installed
            && row.Source == "installed");
    }

    [Fact]
    public async Task UnknownInstanceRefusesWithTheStableCode()
    {
        var store = new InMemoryStore();
        var versions = new MinecraftGameVersions(() => store, () => new FakeCatalog());

        var list = async () => await versions.ListAsync("missing");

        var exception = (await list.Should().ThrowAsync<GameUpdateException>()).Which;
        exception.Code.Should().Be(GameUpdateErrorCodes.NoInstance);
    }

    private sealed class FakeCatalog : IMinecraftVersionCatalog
    {
        public IReadOnlyList<MinecraftVersionInfo> Versions { get; init; } = [];

        public IReadOnlyList<string> Compatible { get; init; } = [];

        public Task<IReadOnlyList<MinecraftVersionInfo>> ListVersionsAsync(
            CancellationToken ct = default) => Task.FromResult(Versions);

        public Task<IReadOnlyList<string>> CompatibleGameVersionsAsync(
            string loaderUid,
            string loaderVersion,
            CancellationToken ct = default) => Task.FromResult(Compatible);

        public Task<IReadOnlyList<MinecraftLoaderInfo>> ListLoadersAsync(
            string minecraftVersion,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MinecraftLoaderInfo>>([]);

        public Task<IReadOnlyList<MinecraftLoaderReleaseInfo>> ListLoaderVersionsAsync(
            string loader,
            string? minecraftVersion = null,
            CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MinecraftLoaderReleaseInfo>>([]);

        public Task<CatalogRefreshResult> RefreshAsync(CancellationToken ct = default) =>
            Task.FromResult(new CatalogRefreshResult(0, false, false, null));
    }
}
