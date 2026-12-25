using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Mods;
using Re.Testing;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftInstanceCopierTests
{
    [Fact]
    public async Task Copies_files_state_and_retargets_managed_java()
    {
        using var temp = new TempDirectory();
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var source = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", MinecraftLoader.Fabric("0.15.11"),
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed, RequiredMajor: 17),
            Launch: new MinecraftLaunchSettings(MaximumMemoryMiB: 8192),
            Group: "Survival",
            Notes: "keep this one"));
        var sourceRoot = Path.Combine(temp.Path, source.StorageRoot);
        Directory.CreateDirectory(Path.Combine(sourceRoot, "mods"));
        File.WriteAllText(Path.Combine(sourceRoot, "options.txt"), "fov:0.5\n");
        File.WriteAllBytes(Path.Combine(sourceRoot, "mods", "sodium.jar"), [1, 2, 3]);
        source = source with { Install = new MinecraftInstallState("2024-01-01T00:00:00Z") };
        await store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, source.Id), source);
        await store.SetAsync(
            new EntityRef(MinecraftModDesiredState.ComponentId, source.Id),
            new MinecraftModDesiredState { Revision = 7 });
        await store.SetAsync(
            new EntityRef(MinecraftManagedJavaState.ComponentId, source.Id),
            new MinecraftManagedJavaState
            {
                Revision = 1,
                Active = Generation(source.StorageRoot),
            });

        var copier = new MinecraftInstanceCopier(store, registry);
        var result = await copier.CopyAsync(source, "copy", "Copy", temp.Path);

        result.Instance.Id.Should().Be("copy");
        result.Instance.DisplayName.Should().Be("Copy");
        result.Instance.Group.Should().Be("Survival");
        result.Instance.Notes.Should().Be("keep this one");
        result.Instance.Install.Should().Be(source.Install);
        result.Files.Should().Be(2);
        result.Bytes.Should().Be(11);
        result.Mods.Should().BeTrue();
        result.ManagedJava.Should().BeTrue();
        File.ReadAllText(Path.Combine(temp.Path, result.Instance.StorageRoot, "options.txt"))
            .Should().Be("fov:0.5\n");
        File.ReadAllBytes(Path.Combine(temp.Path, result.Instance.StorageRoot, "mods", "sodium.jar"))
            .Should().Equal(1, 2, 3);

        var mods = await store.GetAsync<MinecraftModDesiredState>(
            new EntityRef(MinecraftModDesiredState.ComponentId, "copy"));
        mods!.Revision.Should().Be(7);
        var java = await store.GetAsync<MinecraftManagedJavaState>(
            new EntityRef(MinecraftManagedJavaState.ComponentId, "copy"));
        java!.Active!.GenerationTarget.Should().Be(
            "eco.minecraft/instance/copy/runtime/gen");
        java.Active.ExecutableTarget.Should().Be(
            "eco.minecraft/instance/copy/runtime/gen/bin/java");
        java.Active.Artifacts[0].Target.Should().Be(
            "eco.minecraft/instance/copy/runtime-sources/gen/0000-java");

        // The source is untouched, including the Java target that must keep pointing at it.
        File.Exists(Path.Combine(temp.Path, source.StorageRoot, "options.txt")).Should().BeTrue();
        var sourceJava = await store.GetAsync<MinecraftManagedJavaState>(
            new EntityRef(MinecraftManagedJavaState.ComponentId, "main"));
        sourceJava!.Active!.GenerationTarget.Should().Be(
            "eco.minecraft/instance/main/runtime/gen");
    }

    [Fact]
    public async Task Rolls_back_the_target_when_the_source_directory_is_missing()
    {
        using var temp = new TempDirectory();
        var store = new InMemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var source = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var copier = new MinecraftInstanceCopier(store, registry);
        var act = () => copier.CopyAsync(source with { Install = new(ActiveSeal: "installed") },
            "copy", "Copy", temp.Path);

        await act.Should().ThrowAsync<DirectoryNotFoundException>();
        (await registry.GetAsync("copy")).Should().BeNull();
        Directory.Exists(Path.Combine(temp.Path, "eco.minecraft/instance/copy")).Should().BeFalse();
    }

    private static ManagedJavaGeneration Generation(string root) => new(
        "adoptium",
        "temurin-17",
        17,
        "gen",
        $"{root}/runtime/gen",
        $"{root}/runtime/gen/bin/java",
        493,
        ManagedJavaRecipeKind.Files,
        0,
        [],
        [
            new ManagedJavaArtifact(
                "https://api.adoptium.net/v3/binary/17/linux/x64/jdk/hotspot/normal/eclipse",
                "https://api.adoptium.net/",
                $"{root}/runtime-sources/gen/0000-java",
                "bin/java",
                "sha256:abc",
                10,
                Executable: true,
                UnixMode: 493),
        ]);
}
