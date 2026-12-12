using System.IO.Compression;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Components;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftComponentServiceTests
{
    [Fact]
    public async Task MetadataPinsAreValidatedStoredAndReordered()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", Fake.Version));
        var service = new MinecraftComponentService(registry, new FakeSource(
            [new Fake().Component(), LwjglComponent()]));

        var (_, pinned) = await service.AddAsync(
            "main", "org.lwjgl3", "3.3.5", name: null, order: 30);

        pinned.Name.Should().Be("LWJGL 3");
        pinned.Order.Should().Be(30);
        var (_, components) = await service.ListAsync("main");
        components.Should().ContainSingle(component => component.Uid == "org.lwjgl3");

        var (_, reordered) = await service.SetOrderAsync("main", "org.lwjgl3", -5);
        reordered.Order.Should().Be(-5);

        var (_, disabled) = await service.SetEnabledAsync("main", "org.lwjgl3", false);
        disabled.Enabled.Should().BeFalse();
        (await registry.GetAsync("main"))!.Components.Should().ContainSingle()
            .Which.Enabled.Should().BeFalse();

        await service.RemoveAsync("main", "org.lwjgl3");
        (await registry.GetAsync("main"))!.Components.Should().BeEmpty();
    }

    [Fact]
    public async Task AReservedRootAndAnUnknownVersionAreRefused()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", Fake.Version));
        var service = new MinecraftComponentService(registry, new FakeSource(
            [new Fake().Component()]));

        var reserved = () => service.AddAsync(
            "main", WellKnownUids.Minecraft, Fake.Version, null, null);
        await reserved.Should().ThrowAsync<MinecraftComponentException>()
            .Where(exception => exception.Code == MinecraftComponentService.ReservedErrorCode);

        var missing = () => service.AddAsync("main", "org.lwjgl3", "9.9.9", null, null);
        await missing.Should().ThrowAsync<MinecraftComponentException>()
            .Where(exception => exception.Code == MinecraftComponentService.MetadataErrorCode);
    }

    [Fact]
    public async Task ALocalJarIsCopiedAndPinnedByDigest()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var instance = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", Fake.Version));
        var world = Directory.CreateTempSubdirectory("rook-component-world-");
        var source = Path.Combine(world.FullName, "Patch.jar");
        try
        {
            using (var zip = new ZipArchive(
                new FileStream(source, FileMode.CreateNew, FileAccess.Write), ZipArchiveMode.Create))
            {
                using var entry = zip.CreateEntry("patch.txt").Open();
                entry.WriteByte(1);
            }
            var service = new MinecraftComponentService(
                registry, new FakeSource([]), world.FullName);

            var (saved, component) = await service.AddLocalAsync(
                "main", source, uid: null, name: "Patch", order: 25,
                mainClass: "example.Main", tweaker: "example.Tweaker",
                jvmArguments: "-Dexample=1", CancellationToken.None);

            component.Uid.Should().StartWith("local.");
            component.Jar.Should().NotBeNull();
            var jar = component.Jar!;
            jar.Should().StartWith("patches/");
            File.Exists(Path.Combine(world.FullName, saved.StorageRoot, jar))
                .Should().BeTrue("the copy belongs to the instance's world root");
        }
        finally
        {
            world.Delete(recursive: true);
        }
    }

    private static MetaComponent LwjglComponent() => new()
    {
        Uid = "org.lwjgl3",
        Version = "3.3.5",
        Kind = ComponentKind.Patch,
        Name = "LWJGL 3",
        Order = 20,
    };
}
