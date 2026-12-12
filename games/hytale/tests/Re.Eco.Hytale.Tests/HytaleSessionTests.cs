using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Module.Testing;
using Re.Platform;
using Re.Product;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleSessionTests
{
    [Fact]
    public async Task A_second_instance_can_launch_while_another_game_session_runs()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, state, first, second, profile) = await PrepareAsync(root);
            var stats = new FakePlayStats(Session("eco:hytale", first.Id, profile.Id));
            var withStats = new HytaleGame(
                state,
                game.Discovery,
                TestTree.Probe(),
                isRunning: () => true,
                stats: stats);
            var launch = new HytaleLaunch(withStats, () => true, stats: stats);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true);

            var blocked = () => launch.DescribeAsync(
                new EntityRef(HytalePlugin.Kind, first.Id), request, CancellationToken.None);
            await blocked.Should().ThrowAsync<HytaleException>()
                .WithMessage("*already running*");

            var other = await launch.DescribeAsync(
                new EntityRef(HytalePlugin.Kind, second.Id), request, CancellationToken.None);
            other.Play!.InstanceId.Should().Be(second.Id);

            var status = await withStats.StatusAsync();
            status.Running.Should().BeTrue();
            status.IsInstanceRunning(first.Id).Should().BeTrue();
            status.IsInstanceRunning(second.Id).Should().BeFalse();
            status.SessionFor(first.Id)!.SessionId.Should().Be("session-1");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static PlaySession Session(string gameId, string instanceId, string accountId) =>
        new(
            SessionId: "session-1",
            GameId: gameId,
            GameName: "Hytale",
            InstanceId: instanceId,
            InstanceName: "instance",
            AccountId: accountId,
            Version: "72",
            Loader: null,
            Source: PlaySessionSources.Kernel,
            Tracking: PlayTrackingModes.Supervised,
            State: PlaySessionStates.Running,
            StartedAt: DateTimeOffset.UtcNow,
            EndedAt: null,
            DurationSeconds: 0,
            ProcessId: 1234,
            ProcessStartedAt: null,
            LastHeartbeatAt: null,
            ExitCode: null,
            Error: null);

    private static async Task<(HytaleGame Game, HytaleState State, HytaleInstance First,
        HytaleInstance Second, HytaleProfile Profile)> PrepareAsync(string root)
    {
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var javaHome = Path.Combine(root, "jre");
        TestTree.Java(javaHome);
        HytaleInstance Add(string id, string name)
        {
            var game = Path.Combine(root, id);
            TestTree.Client(game);
            return new HytaleInstance(
                id,
                name,
                "custom",
                game,
                state.OwnedUserData(id),
                true,
                HytaleLayout.JavaIn(javaHome),
                "release",
                "72",
                null,
                "test");
        }

        var first = await state.AddInstanceAsync(Add("first", "First"), select: true);
        var second = await state.AddInstanceAsync(Add("second", "Second"), select: false);
        var profile = await state.AddProfileAsync("Player", null, select: true);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        return (game, state, first, second, profile);
    }

    [Fact]
    public async Task A_starting_session_is_not_reported_as_another_client()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, state, first, _, profile) = await PrepareAsync(root);
            var starting = Session("eco:hytale", first.Id, profile.Id) with
            {
                State = PlaySessionStates.Starting,
            };
            var stats = new FakePlayStats(starting);
            var launch = new HytaleLaunch(game, () => false, stats: stats);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true);

            var resolved = await launch.DescribeAsync(
                new EntityRef(HytalePlugin.Kind, first.Id), request, CancellationToken.None);

            resolved.Play!.InstanceId.Should().Be(first.Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakePlayStats(params PlaySession[] sessions) : IPlayStats
    {
        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaySession>>(sessions);

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            Task.FromResult(sessions
                .Where(session => string.Equals(
                    session.State, PlaySessionStates.Running, StringComparison.Ordinal))
                .Where(session => string.Equals(session.GameId, gameId, StringComparison.Ordinal))
                .Where(session => string.IsNullOrWhiteSpace(instanceId)
                    || string.Equals(session.InstanceId, instanceId, StringComparison.Ordinal))
                .OrderByDescending(session => session.StartedAt)
                .FirstOrDefault());

        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(sessions.FirstOrDefault());

        public Task<PlaySession?> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            Task.FromResult(new PlaySessionList(sessions));

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
            Task.FromResult<GameStats?>(null);

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameStats>>([]);

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
