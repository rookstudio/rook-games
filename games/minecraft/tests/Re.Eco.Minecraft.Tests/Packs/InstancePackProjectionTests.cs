using FluentAssertions;
using ReLib.Meta.Abstractions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Mods;
using Re.Eco.Minecraft.Packs;

namespace Re.Eco.Minecraft.Tests.Packs;

public sealed class InstancePackProjectionTests
{
    [Fact]
    public void VanillaInstanceProjectsMinecraftRootOnlyAndNoDownloads()
    {
        var recipe = InstancePackProjection.Project(Instance("1.20.1", loader: null), modGeneration: null);

        recipe.ComponentRoots.Should().ContainSingle()
            .Which.Should().Be(new PackComponentRoot(WellKnownUids.Minecraft, "1.20.1"));
        recipe.Downloads.Should().BeEmpty();
        recipe.Overrides.Should().BeEmpty();
        recipe.Generation.Should().Be("instance:my-pack");
    }

    [Fact]
    public void LoaderInstanceProjectsGameAndLoaderRoots()
    {
        var recipe = InstancePackProjection.Project(
            Instance("1.20.1", MinecraftLoader.Fabric("0.15.11")), modGeneration: null);

        recipe.ComponentRoots.Should().Equal(
            new PackComponentRoot(WellKnownUids.Minecraft, "1.20.1"),
            new PackComponentRoot(WellKnownUids.Fabric, "0.15.11"));
    }

    [Fact]
    public void ModsAreRetargetedFromGenerationStagingToPlainModsAndSortedByTarget()
    {
        var generation = new ModGenerationRecipe("gen-7",
        [
            Item("sodium"),
            Item("iris"),
        ]);

        var recipe = InstancePackProjection.Project(
            Instance("1.20.1", MinecraftLoader.Fabric("0.15.11")), generation);

        recipe.Generation.Should().Be("gen-7");
        recipe.Downloads.Select(download => download.Target).Should().Equal("mods/iris.jar", "mods/sodium.jar");
    }

    [Fact]
    public void ModrinthDownloadCarriesMirrorPromiseSizeButNoProviderIds()
    {
        var generation = new ModGenerationRecipe("gen-1", [Item("sodium", size: 4096)]);

        var download = InstancePackProjection
            .Project(Instance("1.20.1", MinecraftLoader.Fabric("0.15.11")), generation)
            .Downloads.Should().ContainSingle().Subject;

        download.Target.Should().Be("mods/sodium.jar");
        download.Mirrors.Should().Equal(new Uri("https://cdn.modrinth.com/sodium.jar"));
        download.Promise.Should().Be("sha512:" + new string('a', 128));
        download.ExactSize.Should().Be(4096);
        download.ProviderProjectId.Should().BeNull();
        download.ProviderVersionId.Should().BeNull();
    }

    [Fact]
    public void CurseForgeDownloadRetainsProjectAndFileIds()
    {
        var generation = new ModGenerationRecipe("gen-1",
        [
            Item("jei", provider: "curseforge", projectId: "238222", fileId: "4593548"),
        ]);

        var download = InstancePackProjection
            .Project(Instance("1.20.1", MinecraftLoader.Forge("47.2.0")), generation)
            .Downloads.Should().ContainSingle().Subject;

        download.ProviderProjectId.Should().Be("238222");
        download.ProviderVersionId.Should().Be("4593548");
    }

    [Fact]
    public void ProvenanceNamesTheInstanceAsAFirstRelease()
    {
        var provenance = InstancePackProjection.Provenance(Instance("1.20.1", loader: null));

        provenance.Format.Should().Be("mrpack");
        provenance.ProjectId.Should().Be("my-pack");
        provenance.Version.Should().Be("1.0.0");
        provenance.Digest.Should().BeEmpty();
        provenance.Name.Should().Be("My Pack");
    }

    private static MinecraftInstance Instance(string gameVersion, MinecraftLoader? loader) => new()
    {
        Id = "my-pack",
        DisplayName = "My Pack",
        GameVersion = gameVersion,
        Loader = loader,
        StorageRoot = "/tmp/my-pack",
    };

    private static ModGenerationItem Item(
        string project,
        long size = 12,
        string provider = "modrinth",
        string? projectId = null,
        string? fileId = null) => new(
            $"mod-generations/gen/mods/{project}.jar",
            new Uri($"https://cdn.modrinth.com/{project}.jar"),
            new Uri($"https://api.modrinth.com/v2/version/{project}"),
            "sha512:" + new string('a', 128),
            size,
            provider,
            projectId ?? project,
            fileId ?? $"{project}-file");
}
