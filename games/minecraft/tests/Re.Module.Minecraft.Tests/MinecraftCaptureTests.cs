using FluentAssertions;
using Re.Eco.Minecraft;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The same game contribution exposes its screenshot directory as a capture source through
/// the existing ICaptureSource seam; no second registration and no guessed path.</summary>
public sealed class MinecraftCaptureTests
{
    [Fact]
    public async Task ContributionDeclaresTheInstanceScreenshotRoot()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var instanceId = await fixture.CreateInstanceAsync("Demo");
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var captures = game.Should().BeAssignableTo<ICaptureSource>().Subject;

        var roots = await captures.ListRootsAsync(new CaptureSourceRequest(instanceId));

        var root = roots.Should().ContainSingle().Subject;
        root.Id.Should().Be("screenshots");
        root.InstanceId.Should().Be(instanceId);
        root.Path.Should().Be(Path.Combine(fixture.StorageRoot(instanceId), "screenshots"));
        Path.IsPathFullyQualified(root.Path).Should().BeTrue();
        root.Extensions.Should().Contain(".png");
        root.MediaKind.Should().Be(CaptureMediaKinds.Image);
    }

    [Fact]
    public async Task UnknownInstanceIsAStableCaptureRefusal()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = (await fixture.Host.ListGamesAsync())
            .Single(status => status.Id == MinecraftPlugin.EcosystemId);
        var captures = game.Should().BeAssignableTo<ICaptureSource>().Subject;

        var failure = await FluentActions.Awaiting(() =>
                captures.ListRootsAsync(new CaptureSourceRequest("missing")))
            .Should().ThrowAsync<CaptureException>();
        failure.Which.Code.Should().Be(CaptureErrorCodes.NoSource);
    }
}
