using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftInstanceResolutionTests
{
    [Fact]
    public async Task RenamingKeepsTheIdButTheNewDisplayNameResolves()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("audit", "Audit", "1.20.1"));

        var renamed = await registry.RenameAsync("audit", "Audit Renamed");
        var resolved = await registry.GetAsync("Audit Renamed");

        renamed.Id.Should().Be("audit");
        resolved.Should().NotBeNull();
        resolved!.Id.Should().Be("audit");
        (await registry.GetAsync("audit"))!.DisplayName.Should().Be("Audit Renamed");
    }

    [Fact]
    public async Task DuplicateDisplayNamesAreRefusedRatherThanPicked()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("one", "Same Name", "1.20.1"));
        await registry.CreateAsync(new CreateMinecraftInstance("two", "Same Name", "1.20.1"));

        var resolve = () => registry.GetAsync("Same Name");

        await resolve.Should().ThrowAsync<MinecraftInstanceAmbiguousException>()
            .WithMessage("*one, two*");
    }

    [Fact]
    public async Task Boundaries_use_the_descriptor_root_and_protect_user_content()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1"));
        var provider = new MinecraftStorageBoundaryProvider(store);

        var result = await provider.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "main"), CancellationToken.None);

        result.WritableRoots.Should().Equal(
            new WritableRootDeclaration(
                "fs", "eco.minecraft/instance/main", Custody.Owned));
        result.SealedSubtrees.Should().Equal(
            new SealedSubtreeDeclaration(
                "fs", "eco.minecraft/instance/main/saves", "minecraft-user-saves", Custody.Borrowed),
            new SealedSubtreeDeclaration(
                "fs", "eco.minecraft/instance/main/config", "minecraft-user-config", Custody.Borrowed),
            new SealedSubtreeDeclaration(
                "fs", "eco.minecraft/instance/main/screenshots", "minecraft-user-screenshots", Custody.Borrowed),
            new SealedSubtreeDeclaration(
                "fs", "eco.minecraft/instance/main/resourcepacks", "minecraft-user-resourcepacks", Custody.Borrowed),
            new SealedSubtreeDeclaration(
                "fs", "eco.minecraft/instance/main/shaderpacks", "minecraft-user-shaderpacks", Custody.Borrowed));
    }

    [Fact]
    public async Task Boundaries_refuse_foreign_and_missing_subjects()
    {
        var provider = new MinecraftStorageBoundaryProvider(new MemoryStore());

        var foreign = () => provider.DescribeAsync(
            new EntityRef("eco:other/instance", "main"), CancellationToken.None);
        var missing = () => provider.DescribeAsync(
            new EntityRef(MinecraftPlugin.Kind, "main"), CancellationToken.None);

        await foreign.Should().ThrowAsync<ArgumentException>();
        await missing.Should().ThrowAsync<MinecraftInstanceNotFoundException>();
    }

    [Fact]
    public async Task Resolver_returns_exact_vanilla_and_fabric_roots()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", "1.20.1", MinecraftLoader.Fabric("0.15.11")));
        var resolver = new MinecraftInstanceResolver(registry);

        var resolved = await resolver.ResolveAsync(
            new EntityRef(MinecraftPlugin.Kind, "fabric"));

        resolved.Roots.Should().Equal(
            new ReLib.Meta.Abstractions.Sourcing.MetaComponentRef
            {
                Uid = WellKnownUids.Minecraft,
                Version = "1.20.1",
            },
            new ReLib.Meta.Abstractions.Sourcing.MetaComponentRef
            {
                Uid = WellKnownUids.Fabric,
                Version = "0.15.11",
            });
    }

    [Fact]
    public async Task Resolver_adopts_a_legacy_version_once_and_reuses_it()
    {
        var store = new MemoryStore();
        var resolver = new MinecraftInstanceResolver(new MinecraftInstanceRegistry(store));
        var subject = new EntityRef(MinecraftPlugin.Kind, "1.20.1");

        var first = await resolver.ResolveAsync(subject);
        var second = await resolver.ResolveAsync(subject);

        first.Instance.AdoptedLegacyLayout.Should().BeTrue();
        first.Instance.StorageRoot.Should().Be("1.20.1");
        second.Should().BeEquivalentTo(first);
        store.SetCount.Should().Be(1);
    }

    [Fact]
    public async Task Resolver_can_refuse_implicit_legacy_adoption()
    {
        var resolver = new MinecraftInstanceResolver(
            new MinecraftInstanceRegistry(new MemoryStore()));

        var act = () => resolver.ResolveAsync(
            new EntityRef(MinecraftPlugin.Kind, "1.20.1"),
            adoptLegacy: false);

        await act.Should().ThrowAsync<MinecraftInstanceNotFoundException>();
    }
}
