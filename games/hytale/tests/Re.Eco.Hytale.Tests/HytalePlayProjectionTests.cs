using FluentAssertions;
using Re.Application.Product;
using Re.Eco.Hytale;
using Re.Module.Hytale;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

/// <summary>Play time belongs to the platform ledger. A status read and a payload command both
/// project it once; the game no longer merges a per-instance copy of its own.</summary>
public sealed class HytalePlayProjectionTests
{
    [Fact]
    public async Task StatusLeavesActivityToThePlatformProjection()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, state) = await ServeAsync(root);
            var instance = (await state.ReadAsync()).Instances.Single();
            var stats = new FakeStats(Stats((instance, 900)));

            var status = await new HytaleGameStatus(game).InspectAsync();
            var view = status.Instances.Should().ContainSingle().Subject;
            view.Activity!.PlayedSeconds.Should().Be(instance.PlayedSeconds,
                "the game contribution never reads the ledger itself");

            var projected = GameStatusPlayProjection.Apply(status, stats.Stats);
            projected.Instances.Should().ContainSingle().Which.Activity!.PlayedSeconds
                .Should().Be(900);
            projected.Targets.Should().ContainSingle().Which.Activity!.PlayedSeconds
                .Should().Be(900);
            stats.Calls.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task InstanceListReadsTheLedgerOnceForEveryInstance()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, state) = await ServeAsync(root);
            var first = (await state.ReadAsync()).Instances.Single();
            var second = await state.AddInstanceAsync(
                new HytaleInstance(
                    "second",
                    "Second",
                    "custom",
                    Path.Combine(root, "second-game"),
                    state.OwnedUserData("second"),
                    OwnsUserData: true,
                    null,
                    "release",
                    "72",
                    null,
                    "test"),
                select: false);
            var stats = new FakeStats(Stats((first, 900), (second, 300)));
            var operations = new HytaleOperations(
                game,
                new HytaleLaunch(game),
                new HytaleInstaller(new HttpClient()),
                new HytaleMirrors(new InMemoryStore()),
                launchWorkflow: null,
                stats: stats);

            var result = await operations.ExecuteAsync(
                "hytale.instance.list",
                new HytaleInstanceListInput(),
                new HytaleProductTestContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var payload = result.Payload.Should().BeOfType<HytaleInstanceList>().Subject;
            payload.Instances.Should().Contain(view =>
                view.Id == first.Id && view.PlayedSeconds == 900);
            payload.Instances.Should().Contain(view =>
                view.Id == second.Id && view.PlayedSeconds == 300);
            stats.Calls.Should().Be(1,
                "one command projects the ledger once, not once per instance");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(HytaleGame Game, HytaleState State)> ServeAsync(string root)
    {
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var gameDirectory = Path.Combine(root, "game");
        TestTree.Client(gameDirectory);
        await state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                OwnsUserData: true,
                null,
                "release",
                "72",
                null,
                "test",
                PlayedSeconds: 120,
                LastPlayed: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)),
            select: true);
        return (new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            isRunning: () => false), state);
    }

    private static GameStats Stats(params (HytaleInstance Instance, long Seconds)[] entries)
    {
        var total = entries.Sum(entry => entry.Seconds);
        return new(
            HytaleGameStatus.EcosystemId,
            "Hytale",
            total,
            entries.Length,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow,
            total,
            entries.Length == 0 ? 0 : entries.Max(entry => entry.Seconds),
            [
                .. entries.Select(entry => new PlayInstanceStats(
                    entry.Instance.Id,
                    entry.Instance.Name,
                    entry.Seconds,
                    1,
                    DateTimeOffset.UtcNow)),
            ]);
    }

    private sealed class FakeStats(params GameStats[] games) : IPlayStats
    {
        public int Calls { get; private set; }

        public IReadOnlyDictionary<string, GameStats> Stats { get; } =
            games.ToDictionary(game => game.GameId, StringComparer.Ordinal);

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<GameStats?>(games.FirstOrDefault(game =>
                string.Equals(game.GameId, gameId, StringComparison.Ordinal)));
        }

        public Task<PlaySession?> CurrentAsync(
            string? gameId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<IReadOnlyList<PlaySession>> RunningAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PlaySession>>([]);

        public Task<PlaySession?> RunningForAsync(
            string gameId, string? instanceId = null, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySession?> GetSessionAsync(
            string sessionId, CancellationToken ct = default) =>
            Task.FromResult<PlaySession?>(null);

        public Task<PlaySessionList> SessionsAsync(
            PlaySessionQuery query, CancellationToken ct = default) =>
            Task.FromResult(new PlaySessionList([]));

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameStats>>(games);

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }
}
