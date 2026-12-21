using FluentAssertions;
using Re.Abi;
using Re.GameKit;
using Re.Testing;

namespace Re.Eco.Sunrise.Tests;

/// <summary>Under the guest boundary the host stages a user-selected import directory inside the
/// module's instances root; the module only moves that staged tree into an owned instance.</summary>
public sealed class SunriseImportStagingTests
{
    [Fact]
    public async Task ImportUsesHostStagingAndMovesIntoTheInstanceHome()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-import-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            var source = Path.Combine(root, "host-selected-source");
            var staging = new RecordingStaging();
            var state = new SunriseState(new InMemoryStore(), layout, staging);
            await state.ListAsync(CancellationToken.None);

            var imported = await state.ImportAsync(
                "Packed", source, "pack", CancellationToken.None);

            imported.Id.Should().Be("packed");
            imported.Kind.Should().Be("pack");
            imported.Selected.Should().BeTrue();
            imported.Home.Should().Be(Path.Combine(layout.Instances, "packed"));

            var request = staging.Requests.Should().ContainSingle().Subject;
            request.SourcePath.Should().Be(Path.GetFullPath(source));
            request.DestinationRoot.Should().Be(layout.Instances);
            Directory.Exists(source).Should().BeFalse(
                "the module never needs local read authority over the source path");
            File.ReadAllText(Path.Combine(imported.Home, "options.txt"))
                .Should().Be("host-staged");
            File.ReadAllText(Path.Combine(imported.Home, "saves", "level.dat"))
                .Should().Be("level");
            Directory.Exists(staging.LastStagedPath).Should().BeFalse(
                "the staged tree becomes the instance home");

            var listed = await state.ListAsync(CancellationToken.None);
            listed.Should().Contain(item =>
                item.Id == "packed" && item.Kind == "pack" && item.Selected);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task FailedImportCleansUpTheStagedTreeAndHome()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-import-{Guid.NewGuid():n}");
        try
        {
            var layout = new SunriseLayout(Path.Combine(root, "data"));
            var source = Path.Combine(root, "host-selected-source");
            var staging = new RecordingStaging();
            var state = new SunriseState(
                new FailingUpdateStore(new InMemoryStore()), layout, staging);

            var import = () => state.ImportAsync(
                "Packed", source, "pack", CancellationToken.None);

            await import.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*could not be updated*");
            var home = Path.Combine(layout.Instances, "packed");
            Directory.Exists(home).Should().BeFalse("no partial instance folder survives");
            Directory.Exists(staging.LastStagedPath).Should().BeFalse(
                "a failed state mutation removes the staged tree");
            (await state.ReadAsync(CancellationToken.None))
                .Should().NotContain(item => item.Id == "packed");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class RecordingStaging : IImportStaging
    {
        public List<ImportStagingRequest> Requests { get; } = [];

        public string LastStagedPath { get; private set; } = string.Empty;

        public Task<StagedImportDirectory> StageDirectoryAsync(
            ImportStagingRequest request,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(request);
            Directory.CreateDirectory(request.DestinationRoot);
            var staged = Path.Combine(
                request.DestinationRoot, "host-stage-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(staged, "saves"));
            File.WriteAllText(Path.Combine(staged, "options.txt"), "host-staged");
            File.WriteAllText(Path.Combine(staged, "saves", "level.dat"), "level");
            LastStagedPath = staged;
            return Task.FromResult(new StagedImportDirectory(staged, 2, 15));
        }
    }

    private sealed class FailingUpdateStore(IStore store) : IStore, IStoreAtomic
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
            _atomic.TryAddAsync(entity, value, ct);

        public Task<StoreWriteResult<T>> UpdateAsync<T>(
            EntityRef entity,
            Func<T, T> update,
            CancellationToken ct = default) where T : class =>
            Task.FromResult(new StoreWriteResult<T>(StoreWriteStatus.Missing, 0, null));
    }
}
