using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Packs;
using Re.Vocab.Core;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftInstanceHealthInspectorTests
{
    [Fact]
    public async Task EmptyStore_ProjectsNoInstances()
    {
        var health = await new MinecraftInstanceHealthInspector(new MemoryStore()).ReadAsync();

        health.Should().BeEmpty();
    }

    [Fact]
    public async Task FreshInstance_ProjectsAllHealthyFacts()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.InstanceId.Should().Be("main");
        health.LayoutOutdated.Should().BeFalse();
        health.InstallIncomplete.Should().BeFalse();
        health.ContentPending.Should().BeFalse();
        health.ExplicitJavaTargetMissing.Should().BeFalse();
        health.ManagedJavaRuntimePending.Should().BeFalse();
        health.ManagedJavaRuntimeUnresolved.Should().BeFalse();
    }

    [Fact]
    public async Task ManagedJavaWithoutAResolvedRuntime_ProjectsUnresolved()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ManagedJavaRuntimeUnresolved.Should().BeTrue();
        health.ManagedJavaRuntimePending.Should().BeFalse();
    }

    [Fact]
    public async Task ManagedJavaResolvedButNotApplied_ProjectsPending()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        await store.SetAsync(
            new EntityRef(MinecraftManagedJavaState.ComponentId, "main"),
            new MinecraftManagedJavaState { Revision = 1, Pending = Generation("main") });

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ManagedJavaRuntimePending.Should().BeTrue();
        health.ManagedJavaRuntimeUnresolved.Should().BeFalse();
    }

    [Fact]
    public async Task ManagedJavaActive_ProjectsNeitherPendingNorUnresolved()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        await store.SetAsync(
            new EntityRef(MinecraftManagedJavaState.ComponentId, "main"),
            new MinecraftManagedJavaState { Revision = 1, Active = Generation("main") });

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ManagedJavaRuntimePending.Should().BeFalse();
        health.ManagedJavaRuntimeUnresolved.Should().BeFalse();
    }

    private static ManagedJavaGeneration Generation(string root)
    {
        const string generation = "abc123def456abc123def456";
        var generationTarget = $"{root}/runtime/{generation}";
        return new ManagedJavaGeneration(
            "adoptium",
            "temurin-17.0.10+7",
            17,
            generation,
            generationTarget,
            $"{generationTarget}/bin/java",
            0x1ED,
            ManagedJavaRecipeKind.TarGzip,
            1,
            [new SourceDeclaration("net", "https://java.example/", "managed Java runtime")],
            [
                new ManagedJavaArtifact(
                    "https://java.example/runtime.tar.gz",
                    "https://java.example/",
                    $"{root}/runtime-sources/{generation}/0000-runtime.tar.gz",
                    "archives/runtime.tar.gz",
                    "sha256:" + new string('a', 64),
                    1234,
                    false,
                    null),
            ]);
    }

    [Fact]
    public async Task DesiredModRevisionAheadOfApplied_ProjectsContentPending()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1", DesiredModRevision: 4));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        // A created instance applies revision 0; a positive desired revision is pending until installed.
        health.ContentPending.Should().BeTrue();
    }

    [Fact]
    public async Task PendingPackGeneration_ProjectsContentPending()
    {
        var store = new MemoryStore();
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));
        var pendingRecipe = new PackGenerationRecipe("gen", [], [], []);
        await store.SetAsync(
            new EntityRef(MinecraftPackDesiredState.ComponentId, "main"),
            new MinecraftPackDesiredState
            {
                Revision = 1,
                PendingGeneration = "gen",
                Generations =
                [
                    new PackGenerationEntry(
                        "gen",
                        new PackProvenance(
                            "mrpack", "cool-pack", "1.0", "sha1:" + new string('a', 40)),
                        pendingRecipe),
                ],
            });

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ContentPending.Should().BeTrue();
    }

    [Fact]
    public async Task ExplicitJavaTargetThatDoesNotExist_ProjectsMissingTarget()
    {
        var store = new MemoryStore();
        var missing = Path.Combine(
            Path.GetTempPath(), $"re-doctor-missing-java-{Guid.NewGuid():N}", "bin", "java");
        await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1",
                Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, missing)));

        var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
            .Should().ContainSingle().Subject;

        health.ExplicitJavaTargetMissing.Should().BeTrue();
    }

    [Fact]
    public async Task ExplicitJavaTargetThatExists_ProjectsPresentTarget()
    {
        var store = new MemoryStore();
        var present = Path.Combine(
            Path.GetTempPath(), $"re-doctor-present-java-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.GetDirectoryName(present)!);
        await File.WriteAllTextAsync(present, string.Empty);
        try
        {
            await new MinecraftInstanceRegistry(store).CreateAsync(
                new CreateMinecraftInstance(
                    "main", "Main", "1.20.1",
                    Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, present)));

            var health = (await new MinecraftInstanceHealthInspector(store).ReadAsync())
                .Should().ContainSingle().Subject;

            health.ExplicitJavaTargetMissing.Should().BeFalse();
        }
        finally
        {
            File.Delete(present);
        }
    }
}
