using System.Text.Json;
using FluentAssertions;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Testing;
using ReLib.Engine.Abstractions.Install;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Tests.Java;

public sealed class MinecraftManagedJavaRegistryTests
{
    private const string Minecraft = "1.20.1";

    [Fact]
    public async Task PreparePersistsPendingGenerationWithoutReplacingActive()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftManagedJavaRegistry(store, instances, Resolver());

        var first = await registry.PrepareAsync("main");
        var active = await registry.ConfirmAppliedAsync(
            "main", first.State.Revision, first.Generation.Generation);
        var second = await registry.PrepareAsync("main");

        first.State.Revision.Should().Be(1);
        active.Active.Should().Be(first.Generation);
        second.State.Revision.Should().Be(2);
        second.State.Active.Should().Be(active.Active);
        second.State.Pending.Should().Be(second.Generation);
        (await registry.GetAsync("main")).Should().Be(second.State);
    }

    [Fact]
    public async Task FailureAndCancellationLeavePersistedStateUntouched()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftManagedJavaRegistry(store, instances, Resolver());
        var pending = await registry.PrepareAsync("main");
        var before = await registry.GetAsync("main");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancellation = async () => await registry.PrepareAsync("main", cancelled.Token);
        var failure = async () => await new MinecraftManagedJavaRegistry(
            store, instances, ThrowingResolver()).PrepareAsync("main");

        await cancellation.Should().ThrowAsync<OperationCanceledException>();
        await failure.Should().ThrowAsync<InvalidOperationException>();
        (await registry.GetAsync("main")).Should().Be(before);
        before.Pending.Should().Be(pending.Generation);
    }

    [Fact]
    public async Task ConfirmationMustMatchTheCurrentPendingRevisionAndGeneration()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftManagedJavaRegistry(store, instances, Resolver());
        var pending = await registry.PrepareAsync("main");

        var wrongRevision = async () => await registry.ConfirmAppliedAsync(
            "main", pending.State.Revision + 1, pending.Generation.Generation);
        var wrongGeneration = async () => await registry.ConfirmAppliedAsync(
            "main", pending.State.Revision, new string('0', 24));

        await wrongRevision.Should().ThrowAsync<ManagedJavaActivationException>();
        await wrongGeneration.Should().ThrowAsync<ManagedJavaActivationException>();
        (await registry.GetAsync("main")).Pending.Should().Be(pending.Generation);
    }

    [Fact]
    public async Task EqualInstancesShareGenerationIdentityButNotActiveDescriptors()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("one", "One", Minecraft));
        await instances.CreateAsync(new CreateMinecraftInstance("two", "Two", Minecraft));
        var registry = new MinecraftManagedJavaRegistry(store, instances, Resolver());

        var one = await registry.PrepareAsync("one");
        var two = await registry.PrepareAsync("two");
        await registry.ConfirmAppliedAsync("one", one.State.Revision, one.Generation.Generation);

        one.Generation.Generation.Should().Be(two.Generation.Generation);
        (await registry.GetAsync("one")).Active.Should().NotBeNull();
        (await registry.GetAsync("two")).Active.Should().BeNull();
    }

    [Fact]
    public async Task PersistedGenerationRebuildsByteIdenticalOfflineSteps()
    {
        var store = new InMemoryStore();
        var instances = new MinecraftInstanceRegistry(store);
        await instances.CreateAsync(new CreateMinecraftInstance("main", "Main", Minecraft));
        var registry = new MinecraftManagedJavaRegistry(store, instances, Resolver());
        var expected = ManagedJavaSteps.Build(await Resolver().ResolveAsync(
            (await instances.GetAsync("main"))!));

        await registry.PrepareAsync("main");
        var reloaded = JsonSerializer.Deserialize<MinecraftManagedJavaState>(
            JsonSerializer.Serialize(await registry.GetAsync("main")))!;
        var rebuilt = ManagedJavaSteps.Build(reloaded.Pending!);

        rebuilt.Select(step => step.Step.Id.Value)
            .Should().Equal(expected.Select(step => step.Step.Id.Value));
        rebuilt.Select(step => step.Expected.Single().Value)
            .Should().Equal(expected.Select(step => step.Expected.Single().Value));
        reloaded.Pending!.ExecutableTarget.Should().EndWith("/bin/java");
        reloaded.Pending.RecipeKind.Should().Be(ManagedJavaRecipeKind.TarGzip);
    }

    private static IManagedJavaResolver Resolver() =>
        new FakeResolver(new ManagedJavaPlanner(new FakeRuntimeService(Plan())));

    private static IManagedJavaResolver ThrowingResolver() => new ThrowingManagedJavaResolver();

    private static JavaRuntimePlan Plan() => new()
    {
        Provider = "adoptium",
        RuntimeId = "temurin-17.0.10+7",
        MajorVersion = 17,
        ExecutablePath = "bin/java",
        ExecutableMode = 0x1ED,
        Recipe = new JavaRuntimeTreeRecipe
        {
            Kind = JavaRuntimeTreeRecipeKind.TarGzip,
            StripLeadingPathComponents = 1,
        },
        Artifacts =
        [
            new JavaRuntimeArtifact
            {
                Url = "https://java.example/runtime.tar.gz",
                DigestAlgorithm = JavaRuntimeDigestAlgorithm.Sha256,
                Digest = new string('a', 64),
                Size = 1234,
                RelativePath = "archives/runtime.tar.gz",
            },
        ],
    };

    private sealed class FakeResolver(ManagedJavaPlanner planner) : IManagedJavaResolver
    {
        public async Task<ManagedJavaGeneration> ResolveAsync(
            MinecraftInstance instance,
            CancellationToken ct = default)
        {
            var plan = await planner.PlanAsync(
                instance.StorageRoot, new JavaRequirement { MajorVersions = [17] }, ct);
            return plan.ToGeneration();
        }
    }

    private sealed class ThrowingManagedJavaResolver : IManagedJavaResolver
    {
        public Task<ManagedJavaGeneration> ResolveAsync(
            MinecraftInstance instance,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("resolver refused");
    }

    private sealed class FakeRuntimeService(JavaRuntimePlan plan) : IJavaRuntimeService
    {
        public Task<JavaRuntimePlan> DescribeAsync(
            JavaRequirement requirement, CancellationToken ct = default) =>
            Task.FromResult(plan);

        public Task<JavaRuntimeResolution> LocateAsync(
            JavaRequirement requirement, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<JavaRuntimeResolution> InspectAsync(
            string javaPath, JavaRequirement requirement, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<JavaRuntimeResolution> ResolveAsync(
            JavaRequirement requirement,
            PathsConfig paths,
            IProgress<FileProgress>? fileProgress = null,
            IProgress<ByteProgress>? byteProgress = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
