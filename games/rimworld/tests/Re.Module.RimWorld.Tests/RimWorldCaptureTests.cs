using FluentAssertions;
using Re.Eco.RimWorld;
using Re.Product;

namespace Re.Module.RimWorld.Tests;

/// <summary>RimWorld declares one local screenshot root beside its saves; the game contributes it
/// through the same ICaptureSource seam and the platform never guesses the folder.</summary>
public sealed class RimWorldCaptureTests
{
    [Fact]
    public async Task GameContributionDeclaresTheLocalScreenshotRoot()
    {
        using var fixture = new RimWorldFixture();
        var game = new RimWorldGameStatus(Workspace(fixture));

        var captures = game.Should().BeAssignableTo<ICaptureSource>().Subject;
        var roots = await captures.ListRootsAsync(new CaptureSourceRequest());

        var root = roots.Should().ContainSingle().Subject;
        root.Id.Should().Be("screenshots");
        root.InstanceId.Should().Be("local");
        root.Path.Should().Be(Path.Combine(fixture.GameConfig, "Screenshots"));
        Path.IsPathFullyQualified(root.Path).Should().BeTrue();
        root.Extensions.Should().Contain(".png");
    }

    [Fact]
    public async Task UnknownInstanceIsAStableCaptureRefusal()
    {
        using var fixture = new RimWorldFixture();
        var game = new RimWorldGameStatus(Workspace(fixture));
        var captures = game.Should().BeAssignableTo<ICaptureSource>().Subject;

        var failure = await FluentActions.Awaiting(() =>
                captures.ListRootsAsync(new CaptureSourceRequest("other")))
            .Should().ThrowAsync<CaptureException>();
        failure.Which.Code.Should().Be(CaptureErrorCodes.NoSource);
    }

    private static RimWorldWorkspace Workspace(RimWorldFixture fixture) => new(
        fixture.Paths.Data,
        environmentGameDir: fixture.Game,
        environmentConfigDir: fixture.GameConfig,
        isGameRunning: () => false,
        platform: RimWorldPlatform.Linux,
        home: Path.Combine(fixture.Root, "home"));
}
