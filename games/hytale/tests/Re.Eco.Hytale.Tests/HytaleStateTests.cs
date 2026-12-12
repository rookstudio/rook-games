using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleStateTests
{
    [Fact]
    public async Task PersistsInstancesAndProfilesInTheTypedStore()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new InMemoryStore();
            var state = new HytaleState(store, data);
            var instance = await state.AddInstanceAsync(
                new HytaleInstance(
                    "play",
                    "Play",
                    "custom",
                    Path.Combine(root, "game"),
                    state.OwnedUserData("play"),
                    true,
                    "/java",
                    "release",
                    "72",
                    "2026.09.08",
                    "test"),
                select: true);
            var profile = await state.AddProfileAsync("Player", null, select: true);

            var read = await new HytaleState(store, data).ReadAsync();
            read.Instances.Should().ContainSingle();
            read.Instances[0].Id.Should().Be(instance.Id);
            read.SelectedInstanceId.Should().Be(instance.Id);
            read.Profiles.Should().ContainSingle();
            read.Profiles[0].Uuid.Should().Be(profile.Uuid);
            read.SelectedProfileId.Should().Be(profile.Id);
            File.Exists(Path.Combine(data, "state.json")).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsDuplicateNamesAndGameDirectories()
    {
        var root = TestTree.NewRoot();
        try
        {
            var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
            var game = Path.Combine(root, "game");
            await state.AddInstanceAsync(
                new HytaleInstance("a", "One", "custom", game, state.OwnedUserData("a"),
                    true, null, "release", null, null, "test"),
                select: true);
            var duplicateName = () => state.AddInstanceAsync(
                new HytaleInstance("b", "One", "custom", Path.Combine(root, "other"),
                    state.OwnedUserData("b"), true, null, "release", null, null, "test"),
                select: false);
            await duplicateName.Should().ThrowAsync<HytaleException>()
                .WithMessage("*named 'One'*");
            var duplicateDirectory = () => state.AddInstanceAsync(
                new HytaleInstance("c", "Two", "custom", game, state.OwnedUserData("c"),
                    true, null, "release", null, null, "test"),
                select: false);
            await duplicateDirectory.Should().ThrowAsync<HytaleException>()
                .WithMessage("*already registered*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RemovesOnlyOwnedUserData()
    {
        var root = TestTree.NewRoot();
        try
        {
            var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
            var owned = state.OwnedUserData("owned");
            Directory.CreateDirectory(owned);
            File.WriteAllText(Path.Combine(owned, "world.dat"), "data");
            await state.AddInstanceAsync(
                new HytaleInstance("owned", "Owned", "custom", Path.Combine(root, "game"),
                    owned, true, null, "release", null, null, "test"),
                select: true);
            var borrowed = Path.Combine(root, "borrowed");
            Directory.CreateDirectory(borrowed);
            await state.AddInstanceAsync(
                new HytaleInstance("borrowed", "Borrowed", "custom",
                    Path.Combine(root, "game2"), borrowed, false, null, "release", null, null,
                    "test"),
                select: false);

            await state.RemoveInstanceAsync("owned", deleteUserData: true);
            Directory.Exists(owned).Should().BeFalse();
            var removeBorrowed = () => state.RemoveInstanceAsync(
                "borrowed", deleteUserData: true);
            await removeBorrowed.Should().ThrowAsync<HytaleException>()
                .WithMessage("*does not own*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentWritersKeepBothProfiles()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new YieldingStore(new InMemoryStore());
            var first = new HytaleState(store, data);
            var second = new HytaleState(store, data);
            await first.AddInstanceAsync(
                new HytaleInstance("play", "Play", "custom", Path.Combine(root, "game"),
                    first.OwnedUserData("play"), true, null, "release", null, null, "test"),
                select: true);

            await Task.WhenAll(
                first.AddProfileAsync("One", null, select: false),
                second.AddProfileAsync("Two", null, select: false));

            var read = await first.ReadAsync();
            read.Profiles.Select(profile => profile.Name)
                .Should().BeEquivalentTo(["One", "Two"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentPlayRecordsAccumulateInOneTransaction()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new YieldingStore(new InMemoryStore());
            var first = new HytaleState(store, data);
            var second = new HytaleState(store, data);
            await first.AddInstanceAsync(
                new HytaleInstance("play", "Play", "custom", Path.Combine(root, "game"),
                    first.OwnedUserData("play"), true, null, "release", null, null, "test"),
                select: true);

            await Task.WhenAll(
                first.RecordPlayAsync("play", TimeSpan.FromSeconds(1)),
                second.RecordPlayAsync("play", TimeSpan.FromSeconds(1)));

            var read = await first.ReadAsync();
            read.Instances.Should().ContainSingle()
                .Which.PlayedSeconds.Should().Be(2);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentEditsToDifferentInstancesDoNotLoseEachOther()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new YieldingStore(new InMemoryStore());
            var first = new HytaleState(store, data);
            var second = new HytaleState(store, data);
            await first.AddInstanceAsync(
                new HytaleInstance("one", "One", "custom", Path.Combine(root, "game-one"),
                    first.OwnedUserData("one"), true, null, "release", null, null, "test"),
                select: true);
            await first.AddInstanceAsync(
                new HytaleInstance("two", "Two", "custom", Path.Combine(root, "game-two"),
                    first.OwnedUserData("two"), true, null, "release", null, null, "test"),
                select: false);

            await Task.WhenAll(
                first.SetInstanceNotesAsync("one", "first notes"),
                second.SetInstanceDescriptionAsync("two", "second description"));

            var read = await first.ReadAsync();
            read.Instances.Single(item => item.Id == "one").Notes.Should().Be("first notes");
            read.Instances.Single(item => item.Id == "two").Description
                .Should().Be("second description");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentAddsWithTheSameNameCannotBothSucceed()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new YieldingStore(new InMemoryStore());
            var first = new HytaleState(store, data);
            var second = new HytaleState(store, data);
            var one = new HytaleInstance(
                "one", "Same", "custom", Path.Combine(root, "game-one"),
                first.OwnedUserData("one"), true, null, "release", null, null, "test");
            var two = new HytaleInstance(
                "two", "Same", "custom", Path.Combine(root, "game-two"),
                second.OwnedUserData("two"), true, null, "release", null, null, "test");

            var errors = await Task.WhenAll(
                Record.ExceptionAsync(() => first.AddInstanceAsync(one, select: true)),
                Record.ExceptionAsync(() => second.AddInstanceAsync(two, select: true)));

            errors.Count(error => error is HytaleInstanceNameConflictException).Should().Be(1);
            errors.Count(error => error is null).Should().Be(1);
            var read = await first.ReadAsync();
            read.Instances.Should().ContainSingle();
            read.Instances[0].Name.Should().Be("Same");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MigratesAStoredIndexToTheUniquenessMaps()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new InMemoryStore();
            var instance = new HytaleInstance(
                "play", "Play", "custom", Path.Combine(root, "game"),
                Path.Combine(root, "game", "UserData"), true, null, "release", null, null, "test");
            await store.SetAsync(
                new EntityRef(HytaleState.InstanceStoreKind, "play"),
                new HytaleInstanceState(2, instance));
            await store.SetAsync(
                new EntityRef(HytaleState.StoreKind, "index"),
                new HytaleStateIndex(2, "play", null, ["play"], []));

            var state = new HytaleState(store, data);
            var read = await state.ReadAsync();

            read.SchemaVersion.Should().Be(3);
            var index = await store.GetAsync<HytaleStateIndex>(
                new EntityRef(HytaleState.StoreKind, "index"));
            index.Should().NotBeNull();
            index!.SchemaVersion.Should().Be(3);
            index.InstanceNames.Should().Contain("play", "play");
            index.InstanceDirectories.Should().Contain(instance.GameDirectory!, "play");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SplitsAStoredWholeDocumentIntoEntities()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            var store = new InMemoryStore();
            var legacy = new HytaleStateDocument(
                1,
                "play",
                "player",
                [
                    new HytaleInstance(
                        "play",
                        "Play",
                        "custom",
                        Path.Combine(root, "game"),
                        Path.Combine(root, "game", "UserData"),
                        false,
                        "/java",
                        "release",
                        "72",
                        "2026.09.08",
                        "test"),
                ],
                [
                    new HytaleProfile(
                        "player",
                        "Player",
                        "11111111-1111-4111-8111-111111111111",
                        DateTimeOffset.UtcNow),
                ]);
            await store.SetAsync(new EntityRef(HytaleState.StoreKind, "root"), legacy);

            var state = new HytaleState(store, data);
            var read = await state.ReadAsync();

            read.Instances.Should().ContainSingle().Which.Id.Should().Be("play");
            read.Profiles.Should().ContainSingle().Which.Id.Should().Be("player");
            (await store.GetAsync<HytaleStateDocument>(
                new EntityRef(HytaleState.StoreKind, "root"))).Should().BeNull();
            (await store.GetAsync<HytaleInstanceState>(
                new EntityRef(HytaleState.InstanceStoreKind, "play"))).Should().NotBeNull();
            (await store.GetAsync<HytaleProfileState>(
                new EntityRef(HytaleState.ProfileStoreKind, "player"))).Should().NotBeNull();
            (await store.GetAsync<HytaleStateIndex>(
                new EntityRef(HytaleState.StoreKind, "index"))).Should().NotBeNull();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MigratesALegacyStateFileOnceAndKeepsABackup()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            var legacy = new HytaleStateDocument(
                1,
                "play",
                "player",
                [
                    new HytaleInstance(
                        "play",
                        "Play",
                        "custom",
                        Path.Combine(root, "game"),
                        Path.Combine(root, "game", "UserData"),
                        false,
                        "/java",
                        "release",
                        "72",
                        "2026.09.08",
                        "test"),
                ],
                [
                    new HytaleProfile(
                        "player",
                        "Player",
                        "11111111-1111-4111-8111-111111111111",
                        DateTimeOffset.UtcNow),
                ]);
            await File.WriteAllTextAsync(
                Path.Combine(data, "state.json"),
                JsonSerializer.Serialize(
                    legacy, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

            var state = new HytaleState(new InMemoryStore(), data);
            var read = await state.ReadAsync();
            read.Instances.Should().ContainSingle().Which.Id.Should().Be("play");
            read.Profiles.Should().ContainSingle().Which.Id.Should().Be("player");
            read.SelectedInstanceId.Should().Be("play");
            read.SelectedProfileId.Should().Be("player");

            File.Exists(state.StatePath).Should().BeFalse();
            File.Exists(state.BackupPath).Should().BeTrue();
            (await File.ReadAllTextAsync(state.BackupPath)).Should().Contain("\"play\"");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ResolvesLegacyAmbiguousNamesInsteadOfGuessing()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            await File.WriteAllTextAsync(
                Path.Combine(data, "state.json"),
                "{\"schemaVersion\":1,\"instances\":[],\"profiles\":["
                + "{\"id\":\"one\",\"name\":\"Player\",\"uuid\":"
                + "\"11111111-1111-4111-8111-111111111111\"},"
                + "{\"id\":\"two\",\"name\":\"Player\",\"uuid\":"
                + "\"22222222-2222-4222-8222-222222222222\"}]}");
            var state = new HytaleState(new InMemoryStore(), data);
            var document = await state.ReadAsync();
            var resolve = () => HytaleState.ResolveProfile(document, "Player");
            resolve.Should().Throw<HytaleProfileAmbiguousException>();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RejectsStateFromANewerSchema()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            await File.WriteAllTextAsync(
                Path.Combine(data, "state.json"),
                "{\"schemaVersion\":9,\"instances\":[],\"profiles\":[]}");
            var state = new HytaleState(new InMemoryStore(), data);
            var read = () => state.ReadAsync();
            await read.Should().ThrowAsync<HytaleException>()
                .WithMessage("*schema 9*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportRefusesATypeMismatchAndKeepsTheLegacyFile()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            var state = new HytaleState(new TypeMismatchStore(new InMemoryStore()), data);
            await File.WriteAllTextAsync(
                state.StatePath,
                "{\"schemaVersion\":1,\"instances\":[],\"profiles\":[]}");

            var read = () => state.ReadAsync();

            await read.Should().ThrowAsync<HytaleException>()
                .WithMessage("*occupied by another type*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImportRefusesAlreadyExistsWithAnotherTypeAndKeepsTheLegacyFile()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            var store = new InMemoryStore();
            await store.SetAsync(
                new EntityRef(HytaleState.StoreKind, "root"),
                new ForeignState("other"));
            var state = new HytaleState(store, data);
            await File.WriteAllTextAsync(
                state.StatePath,
                "{\"schemaVersion\":1,\"instances\":[],\"profiles\":[]}");

            var read = () => state.ReadAsync();

            await read.Should().ThrowAsync<HytaleException>()
                .WithMessage("*holds no Hytale state document*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("{\"schemaVersion\":1,\"instances\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"profiles\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"instances\":null,\"profiles\":[]}")]
    public async Task RejectsPartialLegacyDocumentsAndKeepsTheLegacyFile(string json)
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            var state = new HytaleState(new InMemoryStore(), data);
            await File.WriteAllTextAsync(state.StatePath, json);

            var read = () => state.ReadAsync();

            await read.Should().ThrowAsync<HytaleException>()
                .WithMessage("*incomplete*");
            File.Exists(state.StatePath).Should().BeTrue();
            File.Exists(state.BackupPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AcceptsAnExplicitlyEmptyLegacyDocumentAndKeepsABackup()
    {
        var root = TestTree.NewRoot();
        try
        {
            var data = Path.Combine(root, "data");
            Directory.CreateDirectory(data);
            var state = new HytaleState(new InMemoryStore(), data);
            await File.WriteAllTextAsync(
                state.StatePath,
                "{\"schemaVersion\":1,\"instances\":[],\"profiles\":[]}");

            var read = await state.ReadAsync();

            read.Instances.Should().BeEmpty();
            read.Profiles.Should().BeEmpty();
            File.Exists(state.StatePath).Should().BeFalse();
            File.Exists(state.BackupPath).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
