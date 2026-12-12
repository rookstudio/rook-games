using FluentAssertions;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleLogsTests
{
    [Fact]
    public async Task ListsGameCrashAndSystemSourcesNewestFirst()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var one = Path.Combine(instance.UserDataDirectory, "Logs", "one.log");
            var two = Path.Combine(instance.UserDataDirectory, "Logs", "two.log");
            var crash = Path.Combine(instance.UserDataDirectory, "CrashReports", "crash.log");
            var other = Path.Combine(instance.UserDataDirectory, "Crashes", "other.log");
            var system = Path.Combine(instance.GameDirectory, "hs_err_pid1.log");
            Write(one, "first", "second", "third");
            Write(two, "alpha", "beta", "gamma", "delta", "epsilon");
            Write(crash, "crash line");
            Write(other, "other crash line");
            Write(system, "jvm crash line");
            Stamp(one, 10, 0);
            Stamp(two, 10, 10);
            Stamp(crash, 10, 5);
            Stamp(other, 10, 4);
            Stamp(system, 10, 7);

            var sources = await logs.ListAsync(instance.Id);

            sources.Select(source => source.Id).Should().Equal(
                "game-two.log",
                "system-hs_err_pid1.log",
                "crash-crash.log",
                "crash-other.log",
                "game-one.log");
            sources.Select(source => source.Kind).Should().Equal(
                "game", "system", "crash", "crash", "game");
            sources.Should().OnlyContain(source => source.Bytes > 0);
            sources[0].LastWrite.Should().BeAfter(sources[1].LastWrite);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TailsNewestSourceByDefault()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var one = Path.Combine(instance.UserDataDirectory, "Logs", "one.log");
            var two = Path.Combine(instance.UserDataDirectory, "Logs", "two.log");
            Write(one, "first", "second", "third");
            Write(two, "alpha", "beta", "gamma", "delta", "epsilon");
            Stamp(one, 10, 0);
            Stamp(two, 10, 10);

            var tail = await logs.TailAsync(instance.Id, sourceId: null, lines: 100);

            tail.SourceId.Should().Be("game-two.log");
            tail.Kind.Should().Be("game");
            tail.Path.Should().Be(two);
            tail.Entries.Select(entry => entry.Text).Should().Equal(
                "alpha", "beta", "gamma", "delta", "epsilon");
            tail.Warning.Should().BeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TailsExplicitSourceAndKeepsOnlyLastLines()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var one = Path.Combine(instance.UserDataDirectory, "Logs", "one.log");
            var two = Path.Combine(instance.UserDataDirectory, "Logs", "two.log");
            Write(one, "first", "second", "third");
            Write(two, "alpha", "beta", "gamma", "delta", "epsilon");
            Stamp(one, 10, 0);
            Stamp(two, 10, 10);

            var explicitTail = await logs.TailAsync(instance.Id, "game-one.log", lines: 100);
            explicitTail.SourceId.Should().Be("game-one.log");
            explicitTail.Entries.Select(entry => entry.Text).Should().Equal(
                "first", "second", "third");

            var lastTwo = await logs.TailAsync(instance.Id, "game-two.log", lines: 2);
            lastTwo.Entries.Select(entry => entry.Text).Should().Equal("delta", "epsilon");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FiltersAndPagesMatchingLinesBackwards()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var log = Path.Combine(instance.UserDataDirectory, "Logs", "server.log");
            Write(
                log,
                "error one",
                "info a",
                "warn b",
                "error two",
                "info c",
                "error three");
            Stamp(log, 10, 0);

            var lastTwo = await logs.TailAsync(
                instance.Id, "game-server.log", lines: 2, filter: "ERROR");
            lastTwo.Entries.Select(entry => entry.Text).Should().Equal("error two", "error three");
            lastTwo.TotalLines.Should().Be(3);
            lastTwo.StartLine.Should().Be(1);

            var older = await logs.TailAsync(
                instance.Id, "game-server.log", lines: 2, filter: "error", skip: 2);
            older.Entries.Select(entry => entry.Text).Should().Equal("error one");
            older.StartLine.Should().Be(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ParsesLevelsAndFiltersByMinimumSeverity()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var log = Path.Combine(instance.UserDataDirectory, "Logs", "server.log");
            Write(
                log,
                "[12:00:00] [main/INFO] started",
                "[12:00:01] [main/WARN] slow",
                "[12:00:02] [main/ERROR] failed",
                "no level");
            Stamp(log, 10, 0);

            var tail = await logs.TailAsync(
                instance.Id, "game-server.log", lines: 10, level: "warn");

            tail.Entries.Select(entry => entry.Text).Should().Equal(
                "[12:00:01] [main/WARN] slow",
                "[12:00:02] [main/ERROR] failed");
            tail.Entries.Select(entry => entry.Level).Should().Equal("warn", "error");
            tail.Levels.Should().Equal(
                new HytaleLogLevelCount("error", 1),
                new HytaleLogLevelCount("warn", 1));
            tail.TotalLines.Should().Be(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CursorReturnsOnlyCompleteNewLines()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var log = Path.Combine(instance.UserDataDirectory, "Logs", "server.log");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            await File.WriteAllTextAsync(log, "one\npart");
            Stamp(log, 10, 0);

            var first = await logs.TailAsync(
                instance.Id, "game-server.log", lines: 10, cursor: 0);
            first.Entries.Select(entry => entry.Text).Should().Equal("one");
            first.NextCursor.Should().Be(4);
            first.Reset.Should().BeFalse();

            await File.AppendAllTextAsync(log, "ial\ntwo\n");
            var second = await logs.TailAsync(
                instance.Id, "game-server.log", lines: 10, cursor: first.NextCursor);
            second.Entries.Select(entry => entry.Text).Should().Equal("partial", "two");
            second.NextCursor.Should().Be(new FileInfo(log).Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FollowYieldsNewCompleteBatchesFromACursor()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var log = Path.Combine(instance.UserDataDirectory, "Logs", "server.log");
            Write(log, "[INFO] old");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var stream = logs.FollowAsync(
                instance.Id,
                "game-server.log",
                cursor: 0,
                interval: TimeSpan.FromMilliseconds(20),
                ct: cts.Token).GetAsyncEnumerator(cts.Token);

            (await stream.MoveNextAsync()).Should().BeTrue();
            stream.Current.Entries.Select(entry => entry.Text).Should().Equal("[INFO] old");
            await File.AppendAllTextAsync(log, "[WARN] new\n");

            (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().BeTrue();
            stream.Current.Entries.Should().ContainSingle()
                .Which.Level.Should().Be("warn");
            stream.Current.Entries[0].Text.Should().Be("[WARN] new");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FollowSwitchesToANewerSourceWhenNoSourceIsNamed()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var first = Path.Combine(instance.UserDataDirectory, "Logs", "server-old.log");
            Write(first, "[INFO] old");
            Stamp(first, 10, 0);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var stream = logs.FollowAsync(
                instance.Id,
                sourceId: null,
                cursor: 0,
                interval: TimeSpan.FromMilliseconds(20),
                ct: cts.Token).GetAsyncEnumerator(cts.Token);

            (await stream.MoveNextAsync()).Should().BeTrue();
            stream.Current.SourceId.Should().Be("game-server-old.log");

            var second = Path.Combine(instance.UserDataDirectory, "Logs", "server-new.log");
            Write(second, "[INFO] new");
            Stamp(second, 10, 10);

            (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().BeTrue();
            stream.Current.Reset.Should().BeTrue();
            stream.Current.SourceId.Should().Be("game-server-new.log");

            (await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
                .Should().BeTrue();
            stream.Current.Entries.Select(entry => entry.Text).Should().Equal("[INFO] new");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAnUnknownLevelFilter()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            Write(Path.Combine(instance.UserDataDirectory, "Logs", "one.log"), "[INFO] one");

            var act = () => logs.TailAsync(
                instance.Id, "game-one.log", lines: 10, level: "verbose");

            await act.Should().ThrowAsync<HytaleException>()
                .WithMessage("*Unknown Hytale log level*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RedactsSessionTokensInTail()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var two = Path.Combine(instance.UserDataDirectory, "Logs", "two.log");
            Write(
                two,
                "alpha",
                "identity-token=SECRET123",
                "gamma --session-token CLI456",
                "delta");
            Stamp(two, 10, 10);

            var tail = await logs.TailAsync(instance.Id, "game-two.log", lines: 100);
            var text = string.Join('\n', tail.Entries.Select(entry => entry.Text));

            text.Should().NotContain("SECRET123");
            text.Should().NotContain("CLI456");
            text.Should().Contain("identity-token=[redacted]");
            text.Should().Contain("--session-token [redacted]");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CrashDirectoriesDecideTheKindNotTheFileName()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            var report = Path.Combine(instance.UserDataDirectory, "CrashReports", "client.log");
            var legacy = Path.Combine(instance.UserDataDirectory, "Crashes", "client.log");
            Write(report, "report line");
            Write(legacy, "legacy line");
            Stamp(report, 10, 5);
            Stamp(legacy, 10, 4);

            var sources = await logs.ListAsync(instance.Id);
            sources.Should().Contain(source =>
                source.Id == "crash-client.log" && source.Kind == "crash");
            sources.Should().Contain(source =>
                source.Id == "crash-client.log-2" && source.Kind == "crash");

            var tail = await logs.TailAsync(instance.Id, "crash-client.log", lines: 10);
            tail.Kind.Should().Be("crash");
            tail.Entries.Should().ContainSingle().Which.Text.Should().Be("report line");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesTraversalAndMissingSourceWithTheListingCommand()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance) = await PrepareAsync(root);
            var logs = new HytaleLogs(game);
            Write(Path.Combine(instance.UserDataDirectory, "Logs", "one.log"), "first");

            var traversal = () => logs.TailAsync(instance.Id, "../game-one.log", lines: 10);
            await traversal.Should().ThrowAsync<HytaleException>()
                .WithMessage("*rl hytale logs list*");

            var missing = () => logs.TailAsync(instance.Id, "game-missing.log", lines: 10);
            await missing.Should().ThrowAsync<HytaleException>()
                .WithMessage("*No Hytale log source*game-missing.log*rl hytale logs list*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(HytaleGame Game, HytaleInstance Instance)> PrepareAsync(string root)
    {
        var gameDirectory = Path.Combine(root, "game");
        TestTree.Client(gameDirectory);
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var instance = await state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                true,
                null,
                "release",
                null,
                null,
                "test"),
            select: true);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);
        return (game, instance);
    }

    private static void Write(string path, params string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }

    private static void Stamp(string path, int hour, int minute) =>
        File.SetLastWriteTimeUtc(
            path, new DateTime(2026, 12, 12, hour, minute, 0, DateTimeKind.Utc));
}
