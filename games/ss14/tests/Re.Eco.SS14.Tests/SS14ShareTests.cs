using FluentAssertions;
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
