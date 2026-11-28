using FluentAssertions;
using Re.Eco.Minecraft.Snapshots;
using Re.Eco.Minecraft.Tests.Instances;

namespace Re.Eco.Minecraft.Tests.Snapshots;

public sealed class MinecraftSnapshotRegistryTests
{
    [Fact]
    public async Task ListReturnsOneInstancesSnapshotsNewestFirst()
    {
        var store = new MemoryStore();
        var registry = new MinecraftSnapshotRegistry(store);
        await registry.SaveAsync(Snapshot("main", "20260101-000000-aaaa", "2026-01-01T00:00:00Z"));
        await registry.SaveAsync(Snapshot("main", "20260201-000000-bbbb", "2026-02-01T00:00:00Z"));
        await registry.SaveAsync(Snapshot("other", "20260301-000000-cccc", "2026-03-01T00:00:00Z"));

        var main = await registry.ListAsync("main");

        main.Select(snapshot => snapshot.SnapshotId)
            .Should().Equal("20260201-000000-bbbb", "20260101-000000-aaaa");
    }

    [Fact]
    public async Task GetAndDeleteAddressBySnapshotKey()
    {
        var store = new MemoryStore();
        var registry = new MinecraftSnapshotRegistry(store);
        await registry.SaveAsync(Snapshot("main", "20260101-000000-aaaa", "2026-01-01T00:00:00Z"));

        (await registry.GetAsync("main:20260101-000000-aaaa")).Should().NotBeNull();
        (await registry.DeleteAsync("main:20260101-000000-aaaa")).Should().BeTrue();
        (await registry.GetAsync("main:20260101-000000-aaaa")).Should().BeNull();
        (await registry.DeleteAsync("main:20260101-000000-aaaa")).Should().BeFalse();
    }

    private static MinecraftSnapshot Snapshot(string instance, string id, string createdUtc) => new()
    {
        Id = $"{instance}:{id}",
        InstanceId = instance,
        SnapshotId = id,
        CreatedUtc = createdUtc,
        GameVersion = "1.20.1",
        Entries = [new MinecraftSnapshotEntry($"eco.minecraft/instance/{instance}/saves/a", "sha256:" + new string('0', 64), 3)],
    };
}
