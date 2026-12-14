using FluentAssertions;
using Re.Eco.Hytale.Tests.Catalog;
using Re.Module.Hytale;
using Re.Product;

namespace Re.Eco.Hytale.Tests;

/// <summary>The game-neutral content edit surface must map to the same mods service the Hytale
/// command uses: enable/disable only, with the profile returned after the write.</summary>
public sealed class HytaleContentEditTests
{
    [Fact]
    public async Task DisableAndEnableGoThroughTheModsService()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (state, game, instance) = TestTree.Instance(root);
            var bytes = CatalogFixtures.Archive("Test", "Alpha", "1.0");
            var sha = CatalogFixtures.Sha256(bytes);
            using var http = new HttpClient(CatalogFixtures.HandlerWithProject(
                "alpha", "Alpha", ("a1", "1.0", "alpha.jar", bytes, sha)));
            var catalog = new HytaleCatalogClient(http);
            var mods = new HytaleModsService(game, catalog);
            await mods.InstallAsync(
                "play", [new HytaleModSelection("modifold", "alpha")], allowDownload: true);
            var content = new HytaleContentGame(game, mods, catalog);

            content.Edits.Should().Be(new ContentEditView(Enabled: true));
            var profile = (await content.ListProfilesAsync()).Should().ContainSingle().Subject;
            profile.Edit.Enabled.Should().BeTrue();
            var id = profile.Entries.Should().ContainSingle().Subject.Id;
            id.Should().Be("modifold:alpha");

            var disabled = await content.SetEnabledAsync(
                new ContentToggleRequest(instance.Id, [id], Enabled: false, Confirmed: true));
            disabled.Entries.Should().ContainSingle().Which.Enabled.Should().BeFalse();
            File.Exists(Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar.disabled"))
                .Should().BeTrue();
            new HytaleContentState(state).Read(instance.Id).Entries
                .Should().ContainSingle().Which.Enabled.Should().BeFalse();

            var enabled = await content.SetEnabledAsync(
                new ContentToggleRequest(instance.Id, [id], Enabled: true, Confirmed: true));
            enabled.Entries.Should().ContainSingle().Which.Enabled.Should().BeTrue();
            File.Exists(Path.Combine(
                HytaleLayout.Mods(instance.UserDataDirectory), "alpha.jar")).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConsentUnknownIdsAndOrderEditsAreTypedRefusals()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, instance) = TestTree.Instance(root);
            using var http = new HttpClient(new UnexpectedHandler());
            var catalog = new HytaleCatalogClient(http);
            var content = new HytaleContentGame(
                game, new HytaleModsService(game, catalog), catalog);

            var noConsent = () => content.SetEnabledAsync(
                new ContentToggleRequest(instance.Id, ["modifold:alpha"], Enabled: false));
            (await noConsent.Should().ThrowAsync<ContentCapabilityException>())
                .Which.Code.Should().Be(ContentErrorCodes.ConsentRequired);

            var unknown = () => content.SetEnabledAsync(
                new ContentToggleRequest(
                    instance.Id, ["modifold:missing"], Enabled: false, Confirmed: true));
            (await unknown.Should().ThrowAsync<ContentCapabilityException>())
                .Which.Code.Should().Be(ContentErrorCodes.InvalidPackage);

            var order = () => content.ReorderAsync(
                new ContentOrderRequest(instance.Id, ["modifold:alpha"], Confirmed: true));
            (await order.Should().ThrowAsync<ContentCapabilityException>())
                .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);

            var sort = () => content.SortAsync(
                new ContentSortRequest(instance.Id, Confirmed: true));
            (await sort.Should().ThrowAsync<ContentCapabilityException>())
                .Which.Code.Should().Be(ContentErrorCodes.EditUnsupported);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

/// <summary>The game-neutral content conflict view must use stable platform kinds, not the game's
/// private tokens, and the status contribution must publish the same map conformance checks.</summary>
public sealed class HytaleContentConformanceTests
{
    [Fact]
    public async Task ConflictMapCoversEveryEmittedCodeAndTheStatusPublishesIt()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, game, _) = TestTree.Instance(root);
            var contribution = new HytaleGameStatus(game);
            var source = contribution
                .Should().BeAssignableTo<IContentConflictKindSource>().Subject;
            var map = source.ConflictKindMap;

            map.Aliases.Keys.Should().Contain(
            [
                HytaleContentGame.ConflictCycle,
                HytaleContentGame.ConflictConflict,
                HytaleContentGame.ConflictMissing,
                HytaleContentGame.ConflictIncompatible,
            ]);
            map.Aliases.Values.Should().OnlyContain(
                value => ContentSortConflictKinds.IsKnown(value));
            map.Map(HytaleContentGame.ConflictCycle)
                .Should().Be(ContentSortConflictKinds.Cycle);
            map.Map(HytaleContentGame.ConflictConflict)
                .Should().Be(ContentSortConflictKinds.Incompatible);
            map.Map(HytaleContentGame.ConflictMissing)
                .Should().Be(ContentSortConflictKinds.Missing);
            map.Map(HytaleContentGame.ConflictIncompatible)
                .Should().Be(ContentSortConflictKinds.Incompatible);

            var status = await contribution.InspectAsync();
            status.Instances.Should().NotBeNull();
            source.ConflictKindMap.Should().BeSameAs(HytaleContentGame.ConflictKindMap);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
