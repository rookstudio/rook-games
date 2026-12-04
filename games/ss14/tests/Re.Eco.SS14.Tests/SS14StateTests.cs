using FluentAssertions;
using Re.Eco.SS14;
using Re.Testing;

namespace Re.Eco.SS14.Tests;

public sealed class SS14StateTests
{
    [Fact]
    public async Task PersistsFavoritesHistoryPoliciesAndHubsAtomically()
    {
        var root = TestRoot.New();
        try
        {
            var store = new InMemoryStore();
            var state = new SS14State(store, root);
            await state.AddFavoriteAsync("ss14://play.example:1212", "Play");
            await state.AddFavoriteAsync("ss14://PLAY.example", "Updated");
            await state.RecordConnectionAsync("ss14://play.example", "Play");
            await state.AcceptPolicyAsync(new SS14PrivacyPolicy(
                "https://example/privacy", "example", "2"));
            await state.AddHubAsync("Community", "https://hub.example/api/");

            var reloaded = new SS14State(store, root);
            var document = await reloaded.ReadAsync();
            document.Favorites.Should().ContainSingle();
            document.Favorites[0].Address.Should().Be("ss14://play.example");
            document.Favorites[0].Name.Should().Be("Updated");
            document.History.Should().ContainSingle().Which.Connections.Should().Be(1);
            document.AcceptedPolicies["example"].Should().Be("2");
            document.Hubs.Should().ContainSingle().Which.Url.Should().Be("https://hub.example/api/");
            document.LastServerAddress.Should().Be("ss14://play.example");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HistoryIsBoundedAndClearable()
    {
        var root = TestRoot.New();
        try
        {
            var state = new SS14State(new InMemoryStore(), root);
            for (var index = 0; index < SS14State.HistoryLimit + 5; index++)
                await state.RecordConnectionAsync($"ss14://server{index}.example:1212", null);
            (await state.ReadAsync()).History.Should().HaveCount(SS14State.HistoryLimit);
            (await state.ClearHistoryAsync()).Should().Be(SS14State.HistoryLimit);
            (await state.ReadAsync()).History.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task PolicyAcceptanceIsVersionExact()
    {
        var root = TestRoot.New();
        try
        {
            var state = new SS14State(new InMemoryStore(), root);
            var oldPolicy = new SS14PrivacyPolicy("https://example", "example", "1");
            var newPolicy = oldPolicy with { Version = "2" };
            var document = await state.ReadAsync();
            SS14State.HasAccepted(document, oldPolicy).Should().BeFalse();
            await state.AcceptPolicyAsync(oldPolicy);
            document = await state.ReadAsync();
            SS14State.HasAccepted(document, oldPolicy).Should().BeTrue();
            SS14State.HasAccepted(document, newPolicy).Should().BeFalse();
            SS14State.HasAccepted(document, null).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
