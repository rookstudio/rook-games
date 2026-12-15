using FluentAssertions;
using Re.Abi;
using Re.Eco.SS14;
using Re.Product.Sharing;
using Re.Testing;

namespace Re.Eco.SS14.Tests;

public sealed class SS14ShareTests
{
    [Fact]
    public async Task CapturesAndAppliesFavoritesAndHubsWithoutSecrets()
    {
        var sourceRoot = TestRoot.New();
        var targetRoot = TestRoot.New();
        try
        {
            var sourceState = new SS14State(new InMemoryStore(), sourceRoot);
            await sourceState.AddFavoriteAsync("ss14://play.example:1212", "Play");
            await sourceState.AddHubAsync("Community", "https://hub.example/api/");
            var source = new SS14ShareGame(sourceState);
            source.PayloadContract.NormalizedReferences.Should().BeFalse();
            source.PayloadContract.AcceptedGap.Should().Contain("game-owned");
            var targets = await source.ListTargetsAsync();
            var target = targets.Should().ContainSingle().Subject;
            var capture = await source.CaptureAsync(new ShareCaptureRequest(
                target, "My servers", null, null, IncludeUserFiles: false));
            capture.Payload.Kind.Should().Be(SS14ShareGame.PayloadKind);
            capture.Payload.Json.Should().NotContain("token");

            var document = new ShareProfileDocument(
                1,
                "profile",
                "My servers",
                null,
                null,
                "eco:ss14",
                "Space Station 14",
                1,
                "revision",
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                capture.Payload,
                capture.Attachments,
                capture.Sources,
                capture.ApproximateBytes);

            var targetState = new SS14State(new InMemoryStore(), targetRoot);
            var destination = new SS14ShareGame(targetState);
            var preview = await destination.PreviewAsync(new SharePreviewRequest(
                document, "servers", Replace: false));
            preview.CanApply.Should().BeTrue();
            var applied = await destination.ApplyAsync(new ShareApplyRequest(
                document, "servers", AllowNetwork: false, AllowWrite: true,
                AllowUserData: false, Replace: false, Force: false, LocalTargetName: null));
            applied.Succeeded.Should().BeTrue();
            var stored = await targetState.ReadAsync();
            stored.Favorites.Should().ContainSingle()
                .Which.Address.Should().Be("ss14://play.example");
            stored.Hubs.Should().ContainSingle()
                .Which.Url.Should().Be("https://hub.example/api/");
            (await destination.FingerprintAsync("servers")).Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(targetRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ReplacePreservesLocalOfficialHubsAndReplacesUserHubs()
    {
        var root = TestRoot.New();
        try
        {
            var store = new InMemoryStore();
            await store.SetAsync(
                new EntityRef("ss14.state", "root"),
                new SS14StateDocument
                {
                    Hubs =
                    [
                        new SS14Hub
                        {
                            Id = "official",
                            Name = "Official SS14 hub",
                            Url = "https://hub.spacestation14.com/",
                            Official = true,
                        },
                        new SS14Hub
                        {
                            Id = "local",
                            Name = "Local hub",
                            Url = "https://local.example/",
                        },
                    ],
                });
            var state = new SS14State(store, root);
            var game = new SS14ShareGame(state);
            var document = ServerDocument(
                """
                {"favorites":[],"hubs":[
                  {"id":"shared","name":"Shared","url":"https://shared.example/api"}
                ]}
                """);

            var result = await game.ApplyAsync(new ShareApplyRequest(
                document, "servers", AllowNetwork: false, AllowWrite: true,
                AllowUserData: false, Replace: true, Force: false, LocalTargetName: null));

            result.Succeeded.Should().BeTrue(result.Detail);
            var stored = await state.ReadAsync();
            stored.Hubs.Should().Contain(hub =>
                hub.Official && hub.Id == "official"
                && hub.Url == "https://hub.spacestation14.com/");
            stored.Hubs.Should().NotContain(hub => hub.Id == "local");
            stored.Hubs.Should().ContainSingle(hub => !hub.Official)
                .Which.Url.Should().Be("https://shared.example/api/");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HubIdsAreDeterministicAndCollisionSafe()
    {
        var sourceRoot = TestRoot.New();
        var firstRoot = TestRoot.New();
        var secondRoot = TestRoot.New();
        try
        {
            var sourceState = new SS14State(new InMemoryStore(), sourceRoot);
            await sourceState.AddHubAsync("Community", "https://one.example/api");
            await sourceState.AddHubAsync("Community", "https://two.example/api");
            await sourceState.AddHubAsync("My Hub", "https://three.example/api");
            await sourceState.AddHubAsync("My-Hub", "https://four.example/api");
            await sourceState.AddHubAsync("Official", "https://five.example/api");
            var source = new SS14ShareGame(sourceState);
            var target = (await source.ListTargetsAsync()).Should().ContainSingle().Subject;
            var capture = await source.CaptureAsync(new ShareCaptureRequest(
                target, "Hubs", null, null, IncludeUserFiles: false));
            var document = ServerDocument(capture.Payload.Json, capture.Payload);

            var firstState = new SS14State(new InMemoryStore(), firstRoot);
            var secondState = new SS14State(new InMemoryStore(), secondRoot);
            var first = await new SS14ShareGame(firstState).ApplyAsync(
                new ShareApplyRequest(
                    document, "servers", false, true, false, true, false, null));
            var second = await new SS14ShareGame(secondState).ApplyAsync(
                new ShareApplyRequest(
                    document, "servers", false, true, false, true, false, null));

            first.Succeeded.Should().BeTrue(first.Detail);
            second.Succeeded.Should().BeTrue(second.Detail);
            var firstHubs = (await firstState.ReadAsync()).Hubs;
            var secondHubs = (await secondState.ReadAsync()).Hubs;
            firstHubs.Should().HaveCount(5);
            firstHubs.Select(hub => hub.Id).Should().OnlyHaveUniqueItems();
            firstHubs.Select(hub => hub.Id).Should().NotContain("official");
            firstHubs.Select(hub => (hub.Name, hub.Url, hub.Id))
                .Should().Equal(secondHubs.Select(hub => (hub.Name, hub.Url, hub.Id)));
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(firstRoot, recursive: true);
            Directory.Delete(secondRoot, recursive: true);
        }
    }

    private static ShareProfileDocument ServerDocument(string json, ShareGamePayload? payload = null) =>
        new(
            1,
            "ss14-profile",
            "Servers",
            null,
            null,
            "eco:ss14",
            "Space Station 14",
            1,
            "revision",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            payload ?? new ShareGamePayload(SS14ShareGame.PayloadKind, json),
            [],
            [new ShareSource("ss14", "ss14://", "Server addresses.")],
            0);

    [Fact]
    public async Task RefusesAWriteWithoutConsent()
    {
        var root = TestRoot.New();
        try
        {
            var state = new SS14State(new InMemoryStore(), root);
            var game = new SS14ShareGame(state);
            var document = new ShareProfileDocument(
                1, "p", "p", null, null, "eco:ss14", "SS14", 1, "r",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                new ShareGamePayload(SS14ShareGame.PayloadKind, "{\"favorites\":[],\"hubs\":[]}"),
                [], [], 0);
            var action = () => game.ApplyAsync(new ShareApplyRequest(
                document, "servers", false, AllowWrite: false, false, false, false, null));
            await action.Should().ThrowAsync<ShareException>()
                .Where(exception => exception.Code == ShareCodes.WriteNotAllowed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
