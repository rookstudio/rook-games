using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Packs;
using Re.Testing;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class MinecraftPackRegistryExistingOverrideTests
{
    private const string Minecraft = "1.20.1";

    [Fact]
    public async Task ImportRefusesAnOverrideThatOverwritesAnOnDiskFileWithoutReplace()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var probed = new List<string>();
        var registry = new MinecraftPackRegistry(store, instances, logical =>
        {
            probed.Add(logical);
            return logical.EndsWith("/options.txt", StringComparison.Ordinal);
        });

        var act = () => registry.ImportAsync("main", Pack());

        await act.Should().ThrowAsync<PackResolutionException>()
            .WithMessage("*already exists*--replace*");
        probed.Should().Contain(target => target.EndsWith("/options.txt", StringComparison.Ordinal),
            "the live instance is probed for the override's on-disk target, not only the archive");
    }

    [Fact]
    public async Task ImportAcceptsTheOverwriteOnlyWithReplaceConsent()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftPackRegistry(store, instances, _ => true);

        var pending = await registry.ImportAsync(
            "main", Pack(), new PackImportOptions(ReplaceExisting: true));

        pending.Recipe.Overrides.Single().ReplaceExisting.Should().BeTrue();
    }

    [Fact]
    public async Task AnAbsentProbeTrustsTheArchiveAndPlacesTheOverride()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftPackRegistry(store, instances);

        var pending = await registry.ImportAsync("main", Pack());

        pending.Recipe.Overrides.Single().ReplaceExisting.Should().BeFalse(
            "with no world to read, an import cannot see the disk and trusts what the archive declares");
    }

    [Fact]
    public async Task WhetherATargetPreExistsDoesNotChangeTheGeneration()
    {
        var clean = await ImportGeneration(_ => false, new PackImportOptions());
        var dirty = await ImportGeneration(_ => true, new PackImportOptions(ReplaceExisting: true));

        dirty.Should().Be(clean,
            "a target already on disk is instance-local and must not change the pack's generation");
    }

    private static async Task<string> ImportGeneration(
        Func<string, bool> probe, PackImportOptions options)
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftPackRegistry(store, instances, probe);
        var pending = await registry.ImportAsync("main", Pack(), options);
        return pending.Recipe.Generation;
    }

    private static InspectedPack Pack()
    {
        var bytes = Encoding.UTF8.GetBytes("options the pack ships");
        var sha512 = Convert.ToHexStringLower(SHA512.HashData(bytes));
        return new InspectedPack(
            "mrpack", "Pack", "1.0.0", "pack",
            [new PackComponentRoot("net.minecraft", Minecraft)],
            [],
            [new PackOverride("overrides/options.txt", "options.txt",
                new Dictionary<string, string> { ["sha512"] = sha512 }, bytes.Length)],
            []);
    }
}
