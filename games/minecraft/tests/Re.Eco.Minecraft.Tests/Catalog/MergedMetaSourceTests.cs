using FluentAssertions;
using Re.Eco.Minecraft.Catalog;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Catalog;

public sealed class MergedMetaSourceTests
{
    [Fact]
    public async Task TheFirstSourceWinsForComponentsAndDuplicateIndexEntries()
    {
        var preferred = CatalogTestSource.Component("loader", "1", "preferred");
        var fallback = CatalogTestSource.Component("loader", "1", "fallback");
        var first = new CatalogTestSource(
            [Reference(preferred, recommended: true)], [preferred]);
        var second = new CatalogTestSource(
            [Reference(fallback, recommended: false)], [fallback]);
        var source = new MergedMetaSource([first, second]);

        var index = await source.GetIndexAsync();
        var component = await source.GetComponentAsync("loader", "1");

        index.Should().ContainSingle().Which.Recommended.Should().BeTrue();
        component!.Name.Should().Be("preferred");
        second.ComponentReads.Should().Be(0);
    }

    [Fact]
    public async Task AFailedSourceDoesNotHideAHealthySource()
    {
        var failure = new MalformedResponseException("broken", "bad document");
        var component = CatalogTestSource.Component("loader", "1", "healthy");
        var source = new MergedMetaSource([
            new CatalogTestSource(failure: failure),
            new CatalogTestSource([Reference(component)], [component]),
        ]);

        var index = await source.GetIndexAsync();
        var answer = await source.GetComponentAsync("loader", "1");

        index.Should().ContainSingle();
        answer.Should().BeSameAs(component);
    }

    [Fact]
    public async Task AFailureIsReportedWhenNoSourceProducesAnIndexEntry()
    {
        var failure = new MalformedResponseException("broken", "bad document");
        var source = new MergedMetaSource([
            new CatalogTestSource(failure: failure),
            new CatalogTestSource(),
        ]);

        var thrown = await Assert.ThrowsAsync<MalformedResponseException>(
            () => source.GetIndexAsync());

        thrown.Should().BeSameAs(failure);
    }

    [Fact]
    public async Task CancellationIsNeverTreatedAsSourceFailure()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var healthy = new CatalogTestSource();
        var source = new MergedMetaSource([new CatalogTestSource(), healthy]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.GetIndexAsync(cancellation.Token));

        healthy.IndexReads.Should().Be(0);
    }

    private static MetaComponentRef Reference(
        MetaComponent component,
        bool recommended = false) => new()
    {
        Uid = component.Uid,
        Version = component.Version,
        Kind = component.Kind,
        Name = component.Name,
        Recommended = recommended,
    };
}
