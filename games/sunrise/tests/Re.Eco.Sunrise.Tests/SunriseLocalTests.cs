using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Product;
using Re.Testing;

namespace Re.Eco.Sunrise.Tests;

/// <summary>Local state is the launcher: the default instance, named instances and installed
/// builds survive without any sunrise-launcher file or process.</summary>
public sealed class SunriseLocalTests
{
    [Fact]
    public async Task CreatesTheDefaultInstanceAndSwitchesBetweenNamedOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var state = new SunriseState(new InMemoryStore(), layout);

            var initial = await state.ListAsync(CancellationToken.None);
            initial.Should().ContainSingle();
            initial[0].Id.Should().Be("sunrise");
            initial[0].Selected.Should().BeTrue();
            Directory.Exists(initial[0].Home).Should().BeTrue();
            File.Exists(state.StatePath).Should().BeFalse(
                "the state lives in the launcher store, not an instances.json file");

            var created = await state.CreateAsync("Survival", CancellationToken.None);
            created.Selected.Should().BeTrue();
            var afterCreate = await state.ListAsync(CancellationToken.None);
            afterCreate.Should().HaveCount(2);
            afterCreate.Single(item => item.Selected).Id.Should().Be("survival");

            var selected = await state.SelectAsync("Sunrise", CancellationToken.None);
            selected.Id.Should().Be("sunrise");
            (await state.ListAsync(CancellationToken.None))
                .Single(item => item.Selected).Id.Should().Be("sunrise");

            await state.RemoveAsync("survival", CancellationToken.None);
            (await state.ListAsync(CancellationToken.None)).Should().ContainSingle()
                .Which.Id.Should().Be("sunrise");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportCopiesAPortFolderIntoAnOwnedInstance()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        var source = Path.Combine(root, "source-pack");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(source);
            File.WriteAllText(Path.Combine(source, "options.txt"), "pack-owned");
            var state = new SunriseState(new InMemoryStore(), layout);
            await state.ListAsync(CancellationToken.None);

            var imported = await state.ImportAsync(
                "Packed", source, "pack", CancellationToken.None);

            imported.Kind.Should().Be("pack");
            imported.Selected.Should().BeTrue();
            File.ReadAllText(Path.Combine(imported.Home, "options.txt"))
                .Should().Be("pack-owned");
            Directory.EnumerateFiles(source).Should().ContainSingle(
                "the source remains untouched");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MissingInstanceIsReportedBeforeTheLastInstanceGuard()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var state = new SunriseState(
                new InMemoryStore(), new SunriseLayout(root));
            await state.ListAsync(CancellationToken.None);

            var remove = async () =>
                await state.RemoveAsync("does-not-exist", CancellationToken.None);

            await remove.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("No Sunrise instance 'does-not-exist'*");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MigratesALegacyInstanceFileOnceAndKeepsABackup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            var home = Path.Combine(layout.Instances, "legacy");
            Directory.CreateDirectory(home);
            var legacy = new
            {
                schema = 1,
                instances = new[]
                {
                    new
                    {
                        id = "legacy",
                        name = "Legacy",
                        home,
                        selected = true,
                        kind = "own",
                    },
                },
            };
            var path = Path.Combine(layout.Root, "instances.json");
            await File.WriteAllTextAsync(
                path,
                JsonSerializer.Serialize(
                    legacy, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

            var store = new InMemoryStore();
            var state = new SunriseState(store, layout);
            var read = await state.ListAsync(CancellationToken.None);

            read.Should().ContainSingle().Which.Id.Should().Be("legacy");
            read[0].Selected.Should().BeTrue();
            File.Exists(state.StatePath).Should().BeFalse();
            File.Exists(state.BackupPath).Should().BeTrue();
            (await File.ReadAllTextAsync(state.BackupPath)).Should().Contain("legacy");

            var recreated = new SunriseState(store, layout);
            (await recreated.ListAsync(CancellationToken.None))
                .Should().ContainSingle().Which.Id.Should().Be("legacy");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentWritersKeepBothInstances()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var store = new YieldingStore(new InMemoryStore());
            var first = new SunriseState(store, layout);
            var second = new SunriseState(store, layout);
            await first.ListAsync(CancellationToken.None);

            await Task.WhenAll(
                first.CreateAsync("One", CancellationToken.None),
                second.CreateAsync("Two", CancellationToken.None));

            var read = await first.ListAsync(CancellationToken.None);
            read.Select(item => item.Name).Should().BeEquivalentTo(["Sunrise", "One", "Two"]);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReadsInstalledBuildsWithoutALauncher()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var version = Path.Combine(layout.Versions, "nightly");
            Directory.CreateDirectory(version);
            File.WriteAllText(Path.Combine(version, ".installed"), string.Empty);
            File.WriteAllText(
                Path.Combine(version, "research-lock.json"),
                """{"minecraft":{"version":"26.3"}}""");
            var resources = Path.Combine(
                version, ".local", "sunrise-client", "26.3");
            Directory.CreateDirectory(resources);
            File.WriteAllText(
                Path.Combine(resources, "sunrise-resources.json"), "{}");
            File.WriteAllText(Path.Combine(layout.Versions, "selected"), "nightly");
            using var http = new HttpClient();
            var launcher = new SunriseLocalLauncher(
                layout,
                new SunriseState(new InMemoryStore(), layout),
                new SunriseInstaller(layout, http));

            var versions = await launcher.VersionsAsync(includeAvailable: false, CancellationToken.None);
            versions.Selected.Should().Be("nightly");
            versions.Entries.Should().ContainSingle().Which.Tag.Should().Be("nightly");

            var status = await launcher.StatusAsync(CancellationToken.None);
            status.LauncherVersion.Should().Be("rl built-in");
            status.SelectedInstance.Should().NotBeNull();
            status.Prepared.Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportRefusesATypeMismatchAndKeepsTheLegacyFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(layout.Root);
            var state = new SunriseState(new TypeMismatchStore(new InMemoryStore()), layout);
            await File.WriteAllTextAsync(
                state.StatePath, "{\"schema\":1,\"instances\":[]}");

            var read = () => state.ListAsync(CancellationToken.None);

            await read.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*occupied by another type*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportRefusesAlreadyExistsWithAnotherTypeAndKeepsTheLegacyFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(layout.Root);
            var store = new InMemoryStore();
            await store.SetAsync(
                new EntityRef(SunriseState.StoreKind, "root"),
                new ForeignState("other"));
            var state = new SunriseState(store, layout);
            await File.WriteAllTextAsync(
                state.StatePath, "{\"schema\":1,\"instances\":[]}");

            var read = () => state.ListAsync(CancellationToken.None);

            await read.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*holds no Sunrise state document*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("{\"schema\":1}")]
    [InlineData("{\"schema\":1,\"instances\":null}")]
    public async Task RejectsPartialLegacyDocumentsAndKeepsTheLegacyFile(string json)
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(layout.Root);
            var state = new SunriseState(new InMemoryStore(), layout);
            await File.WriteAllTextAsync(state.StatePath, json);

            var read = () => state.ListAsync(CancellationToken.None);

            await read.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*incomplete*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AcceptsAnExplicitlyEmptyLegacyDocumentAndKeepsABackup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            Directory.CreateDirectory(layout.Root);
            var state = new SunriseState(new InMemoryStore(), layout);
            await File.WriteAllTextAsync(
                state.StatePath, "{\"schema\":1,\"instances\":[]}");

            var read = await state.ListAsync(CancellationToken.None);

            read.Should().ContainSingle().Which.Id.Should().Be("sunrise");
            File.Exists(state.StatePath).Should().BeFalse();
            File.Exists(state.BackupPath).Should().BeTrue();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MergesRecordedPlayTimeIntoInstanceRows()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-local-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(root);
            var state = new SunriseState(new InMemoryStore(), layout);
            await state.ListAsync(CancellationToken.None);
            var created = await state.CreateAsync("Demo", CancellationToken.None);
            var lastPlayed = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);
            var stats = new FakePlayStats(new GameStats(
                SunriseIds.Ecosystem,
                "Sunrise",
                3725,
                3,
                lastPlayed.AddHours(-2),
                lastPlayed,
                300,
                1200,
                [new PlayInstanceStats(created.Id, created.Name, 3725, 3, lastPlayed)]));
            using var http = new HttpClient();
            var launcher = new SunriseLocalLauncher(
                layout, state, new SunriseInstaller(layout, http), stats);

            var instances = await launcher.InstancesAsync(CancellationToken.None);

            var demo = instances.Single(instance => instance.Id == created.Id);
            demo.PlayedSeconds.Should().Be(3725);
            demo.LastPlayedMilliseconds.Should().Be(lastPlayed.ToUnixTimeMilliseconds());
            instances.Single(instance => instance.Id == "sunrise").PlayedSeconds.Should().Be(0);
            instances.Single(instance => instance.Id == "sunrise")
                .LastPlayedMilliseconds.Should().BeNull();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakePlayStats(GameStats? stats) : IPlayStats
    {
        public Task<PlaySession?> CurrentAsync(string? gameId = null, CancellationToken ct = default) =>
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

        public Task<GameStats?> GetGameAsync(string gameId, CancellationToken ct = default) =>
            Task.FromResult(stats is not null
                && string.Equals(stats.GameId, gameId, StringComparison.Ordinal)
                    ? stats
                    : null);

        public Task<IReadOnlyList<GameStats>> ListGamesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GameStats>>(stats is null ? [] : [stats]);

        public Task<PlayStatsSummary> SummaryAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<int> ReconcileAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task ClearAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>A store that yields before every call, so two writers genuinely interleave and a
    /// lost read-modify-write shows up as a failed assertion instead of a lucky ordering.</summary>
    private sealed class YieldingStore(IStore store) : IStore, IStoreAtomic
    {
        private readonly IStoreAtomic _atomic = (IStoreAtomic)store;

        public async Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class
        {
            await Task.Yield();
            return await store.GetAsync<T>(entity, ct).ConfigureAwait(false);
        }

        public async Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class
        {
            await Task.Yield();
            await store.SetAsync(entity, value, ct).ConfigureAwait(false);
        }

        public async Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class
        {
            await Task.Yield();
            return await store.DeleteAsync<T>(entity, ct).ConfigureAwait(false);
        }

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class =>
            store.QueryAsync<T>(ct);

        public async Task<StoreWriteResult<T>> TryAddAsync<T>(
            EntityRef entity,
            T value,
            CancellationToken ct = default) where T : class
        {
            await Task.Yield();
            return await _atomic.TryAddAsync(entity, value, ct).ConfigureAwait(false);
        }

        public async Task<StoreWriteResult<T>> UpdateAsync<T>(
            EntityRef entity,
            Func<T, T> update,
            CancellationToken ct = default) where T : class
        {
            await Task.Yield();
            return await _atomic.UpdateAsync(entity, update, ct).ConfigureAwait(false);
        }
    }

    private sealed record ForeignState(string Value);

    /// <summary>A store whose insert always reports the address as a different stored type.</summary>
    private sealed class TypeMismatchStore(IStore store) : IStore, IStoreAtomic
    {
        private readonly IStoreAtomic _atomic = (IStoreAtomic)store;

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => store.GetAsync<T>(entity, ct);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class => store.SetAsync(entity, value, ct);

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => store.DeleteAsync<T>(entity, ct);

        public IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            CancellationToken ct = default) where T : class =>
            store.QueryAsync<T>(ct);

        public Task<StoreWriteResult<T>> TryAddAsync<T>(
            EntityRef entity,
            T value,
            CancellationToken ct = default) where T : class =>
            Task.FromResult(new StoreWriteResult<T>(StoreWriteStatus.TypeMismatch, 0, null));

        public Task<StoreWriteResult<T>> UpdateAsync<T>(
            EntityRef entity,
            Func<T, T> update,
            CancellationToken ct = default) where T : class =>
            _atomic.UpdateAsync(entity, update, ct);
    }
}
