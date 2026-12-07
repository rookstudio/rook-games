using FluentAssertions;
using Re.Kernel;
using Re.Module.Testing;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>Snapshot capture/restore over the kernel content store, and store collection's
/// fail-closed mark-and-sweep. These are the product paths that can write user data or delete
/// bytes, so they are tested through the command surface rather than only through pure planners.</summary>
public sealed class MinecraftSnapshotStoreTests
{
    [Fact]
    public async Task SnapshotCreateRestoreAndDeleteAreReversible()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.CreateInstanceAsync("Demo");
        var storage = fixture.StorageRoot("demo");
        var saves = Path.Combine(storage, "saves", "World");
        var config = Path.Combine(storage, "config");
        Directory.CreateDirectory(saves);
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(saves, "level.dat"), "v1");
        File.WriteAllText(Path.Combine(config, "settings.txt"), "one");

        var created = await fixture.Ok(
            "--json", "minecraft", "snapshot", "create", "Demo", "--label", "before");
        var createdPayload = MinecraftModuleFixture.Payload(created.StandardOutput);
        var snapshotId = createdPayload.GetProperty("snapshotId").GetString()!;
        snapshotId.Should().NotBeNullOrWhiteSpace();
        createdPayload.GetProperty("files").GetInt32().Should().Be(2);
        createdPayload.GetProperty("label").GetString().Should().Be("before");

        File.WriteAllText(Path.Combine(saves, "level.dat"), "v2");
        File.WriteAllText(Path.Combine(config, "settings.txt"), "two");

        var refused = await fixture.Host.RunAsync(
            "minecraft", "snapshot", "restore", snapshotId);
        refused.Succeeded.Should().BeFalse();
        File.ReadAllText(Path.Combine(saves, "level.dat")).Should().Be("v2");

        var restored = await fixture.Ok(
            "--json", "minecraft", "snapshot", "restore", snapshotId, "--yes");
        var restoredPayload = MinecraftModuleFixture.Payload(restored.StandardOutput);
        restoredPayload.GetProperty("files").GetInt32().Should().Be(2);
        File.ReadAllText(Path.Combine(saves, "level.dat")).Should().Be("v1");
        File.ReadAllText(Path.Combine(config, "settings.txt")).Should().Be("one");

        var listed = await fixture.Ok(
            "--json", "minecraft", "snapshot", "list", "Demo");
        var snapshots = MinecraftModuleFixture.Payload(listed.StandardOutput)
            .GetProperty("snapshots");
        snapshots.GetArrayLength().Should().Be(2);
        snapshots.EnumerateArray().Should().Contain(snapshot =>
            snapshot.GetProperty("automatic").GetBoolean());

        var deleteRefused = await fixture.Host.RunAsync(
            "minecraft", "snapshot", "delete", snapshotId);
        deleteRefused.Succeeded.Should().BeFalse();
        await fixture.Ok("minecraft", "snapshot", "delete", snapshotId, "--yes");
        var after = await fixture.Ok(
            "--json", "minecraft", "snapshot", "list", "Demo");
        MinecraftModuleFixture.Payload(after.StandardOutput)
            .GetProperty("snapshots").GetArrayLength().Should().Be(1);
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StoreCollectIsADryRunUntilConfirmedAndReclaimsOnlyUnreachableBlobs()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var content = new ContentStore(fixture.Workspace.Store);
        var source = Path.Combine(fixture.Paths.Data, "orphan.bin");
        Directory.CreateDirectory(fixture.Paths.Data);
        await File.WriteAllTextAsync(source, "orphan bytes");
        var blob = await content.AdmitAsync(source, "sha256", CancellationToken.None);

        var dryRun = await fixture.Ok("--json", "minecraft", "store", "collect");
        var dryRunPayload = MinecraftModuleFixture.Payload(dryRun.StandardOutput);
        dryRunPayload.GetProperty("confirmed").GetBoolean().Should().BeFalse();
        dryRunPayload.GetProperty("collectable").GetInt32().Should().Be(1);
        dryRunPayload.GetProperty("collected").GetInt32().Should().Be(0);
        content.Has(blob).Should().BeTrue();

        var swept = await fixture.Ok("--json", "minecraft", "store", "collect", "--yes");
        var sweptPayload = MinecraftModuleFixture.Payload(swept.StandardOutput);
        sweptPayload.GetProperty("confirmed").GetBoolean().Should().BeTrue();
        sweptPayload.GetProperty("collected").GetInt32().Should().Be(1);
        content.Has(blob).Should().BeFalse();
        fixture.Http.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StoreCollectKeepsPlatformSaveReferences()
    {
        var references = new MutableContentReferences();
        await using var fixture = await MinecraftModuleFixture.StartAsync(references);
        var content = new ContentStore(fixture.Workspace.Store);
        var source = Path.Combine(fixture.Paths.Data, "save-blob.bin");
        Directory.CreateDirectory(fixture.Paths.Data);
        await File.WriteAllTextAsync(source, "save snapshot bytes");
        var blob = await content.AdmitAsync(source, "sha256", CancellationToken.None);
        references.Tokens.Add(blob.ToString());

        var kept = await fixture.Ok("--json", "minecraft", "store", "collect", "--yes");
        var keptPayload = MinecraftModuleFixture.Payload(kept.StandardOutput);
        keptPayload.GetProperty("collectable").GetInt32().Should().Be(0);
        keptPayload.GetProperty("collected").GetInt32().Should().Be(0);
        content.Has(blob).Should().BeTrue("a save snapshot still names these bytes");

        references.Tokens.Clear();
        var swept = await fixture.Ok("--json", "minecraft", "store", "collect", "--yes");
        MinecraftModuleFixture.Payload(swept.StandardOutput)
            .GetProperty("collected").GetInt32().Should().Be(1);
        content.Has(blob).Should().BeFalse("deleting the last manifest ends the reference");
        fixture.Http.Requests.Should().BeEmpty();
    }

    private sealed class MutableContentReferences : IContentReferences
    {
        public List<string> Tokens { get; } = [];

        public Task<IReadOnlyList<string>> ListReferencedAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>([.. Tokens]);
    }
}
