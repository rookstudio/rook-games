using FluentAssertions;
using Re.Eco.Valheim;

namespace Re.Module.Valheim.Tests;

public sealed class ValheimNetplayGameTests
{
    [Fact]
    public async Task DiscoverHostIsAlwaysNullBecauseValheimHasNoLanBeacon()
    {
        var game = new ValheimNetplayGame((_, _, _) =>
            throw new InvalidOperationException("Discovery must not launch the game."));

        var endpoint = await game.DiscoverHostAsync(CancellationToken.None);

        endpoint.Should().BeNull();
        game.GameId.Should().Be("valheim");
    }

    [Fact]
    public async Task JoinPassesTheSteamConnectArgumentPairWithTheProxyPort()
    {
        bool? allowLaunch = null;
        IReadOnlyList<string> arguments = [];
        var game = new ValheimNetplayGame((allow, args, _) =>
        {
            allowLaunch = allow;
            arguments = args;
            return Task.FromResult(Accepted());
        });

        await game.LaunchJoinAsync("ignored", "127.0.0.1", 2457, null!, CancellationToken.None);

        allowLaunch.Should().BeTrue();
        arguments.Should().Equal("+connect", "127.0.0.1:2457");
    }

    [Fact]
    public async Task NullInstanceKeepsTheActiveProfileAndStartsTheClient()
    {
        IReadOnlyList<string> arguments = [];
        var game = new ValheimNetplayGame((_, args, _) =>
        {
            arguments = args;
            return Task.FromResult(Accepted());
        });

        var result = await game.LaunchJoinAsync(null, "10.0.0.5", 2456, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        result.Error.Should().BeNull();
        arguments.Should().Equal("+connect", "10.0.0.5:2456");
    }

    [Fact]
    public async Task AcceptedHandoffMapsToStartedWithAnActionableNext()
    {
        var game = new ValheimNetplayGame((_, _, _) =>
            Task.FromResult(Accepted()));

        var result = await game.LaunchJoinAsync(null, "127.0.0.1", 2456, null!, CancellationToken.None);

        result.Started.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Next.Should().Be("rl valheim status");
    }

    [Fact]
    public async Task RefusedHandoffMapsToErrorAndNext()
    {
        var game = new ValheimNetplayGame((_, _, _) => Task.FromResult(
            Result(
                accepted: false,
                error: "Valheim is already running.",
                next: "rl valheim status")));

        var result = await game.LaunchJoinAsync(null, "127.0.0.1", 2456, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("Valheim is already running.");
        result.Next.Should().Be("rl valheim status");
    }

    [Fact]
    public async Task RefusedHandoffWithoutANextGetsTheStatusHint()
    {
        var game = new ValheimNetplayGame((_, _, _) => Task.FromResult(
            Result(accepted: false, error: "Valheim was not found.")));

        var result = await game.LaunchJoinAsync(null, "127.0.0.1", 2456, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("Valheim was not found.");
        result.Next.Should().Be("rl valheim status");
    }

    [Fact]
    public async Task PreviewHandoffNeverMapsToStarted()
    {
        var game = new ValheimNetplayGame((_, _, _) => Task.FromResult(
            Result(accepted: true, preview: true, warning: "Preview only.")));

        var result = await game.LaunchJoinAsync(null, "127.0.0.1", 2456, null!, CancellationToken.None);

        result.Started.Should().BeFalse();
        result.Error.Should().Be("Preview only.");
    }

    private static ValheimLaunchResult Accepted() => Result(accepted: true);

    private static ValheimLaunchResult Result(
        bool accepted,
        bool preview = false,
        string? error = null,
        string? next = null,
        string? warning = null) =>
        new(
            accepted,
            preview,
            "steam",
            accepted ? "external-handoff" : "refused",
            "valheim",
            error,
            next,
            null,
            new Dictionary<string, string>(StringComparer.Ordinal),
            warning,
            new ValheimLoaderState(
                Installed: false,
                Detail: "not installed",
                Version: null,
                FileCount: 0,
                CorePresent: false,
                DoorstopPresent: false,
                ScriptPresent: false));
}
