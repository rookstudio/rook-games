using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Eco.Minecraft.Tests.Instances;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Tests.Java;

public sealed class MinecraftJavaRuntimeFacadeTests
{
    [Fact]
    public async Task Compatible_explicit_runtime_saves_immutable_policy()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17));

        var result = await fixture.Facade.SetAsync("main", "/chosen/java");
        var inspected = await fixture.Facade.InspectAsync("main");

        result.Should().Be(new MinecraftJavaInspection(
            "main", MinecraftJavaMode.Explicit, "/chosen/java", 17));
        inspected.Should().Be(result);
        (await fixture.Registry.GetAsync("main"))!.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, "/chosen/java", 17));
        fixture.Locator.Inspected.Should().Equal("/chosen/java", "/chosen/java");
        fixture.Locator.Discoveries.Should().Be(0);
        fixture.Store.SetCount.Should().Be(2);
    }

    [Fact]
    public async Task Incompatible_explicit_runtime_does_not_mutate_or_discover()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(21, "/compatible/java"));

        var act = () => fixture.Facade.SetAsync("main", "/wrong/java");

        await act.Should().ThrowAsync<JavaRuntimeNotFoundException>();
        (await fixture.Registry.GetAsync("main"))!.Java.Should().Be(new MinecraftJavaPolicy());
        fixture.Locator.Discoveries.Should().Be(0);
        fixture.Store.SetCount.Should().Be(1);
    }

    [Fact]
    public async Task Automatic_policy_discovers_and_saves_only_the_policy()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17, "/discovered/java"));

        var result = await fixture.Facade.SetAsync("main", target: null);

        result.SelectedJavaPath.Should().Be("/discovered/java");
        result.Mode.Should().Be(MinecraftJavaMode.Automatic);
        (await fixture.Registry.GetAsync("main"))!.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Automatic, null, 17));
        fixture.Locator.Inspected.Should().BeEmpty();
        fixture.Locator.Discoveries.Should().Be(1);
        fixture.Store.SetCount.Should().Be(2);
    }

    [Fact]
    public async Task Cancellation_during_selection_does_not_mutate()
    {
        using var cancellation = new CancellationTokenSource();
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17)
        {
            OnInspect = cancellation.Cancel,
        });

        var act = () => fixture.Facade.SetAsync(
            "main", "/chosen/java", cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await fixture.Registry.GetAsync("main"))!.Java.Should().Be(new MinecraftJavaPolicy());
        fixture.Store.SetCount.Should().Be(1);
    }

    [Fact]
    public async Task Managed_selection_prepares_a_pending_generation_and_saves_the_policy()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17));

        var result = await fixture.Facade.SetManagedAsync("main");

        result.Mode.Should().Be(MinecraftJavaMode.Managed);
        result.SelectedJavaPath.Should().Be(fixture.ManagedGeneration.ExecutableTarget);
        result.RequiredMajor.Should().Be(17);
        (await fixture.Registry.GetAsync("main"))!.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Managed, null, 17));
        // The pending generation is recorded but not yet active: a launch must not trust it.
        (await fixture.Managed!.GetAsync("main")).Pending.Should()
            .Be(fixture.ManagedGeneration);
        (await fixture.Managed.GetAsync("main")).Active.Should().BeNull();
        // The locator never runs for a managed selection: no discovery, no inspection.
        fixture.Locator.Discoveries.Should().Be(0);
        fixture.Locator.Inspected.Should().BeEmpty();
    }

    [Fact]
    public async Task Managed_inspection_reports_pending_before_active_without_discovery()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17));
        var pending = await fixture.Facade.SetManagedAsync("main");

        var inspected = await fixture.Facade.InspectAsync("main");

        inspected.Mode.Should().Be(MinecraftJavaMode.Managed);
        inspected.SelectedJavaPath.Should().Be(pending.SelectedJavaPath);
        fixture.Locator.Discoveries.Should().Be(0);
    }

    [Fact]
    public async Task Managed_confirmation_promotes_exactly_the_prepared_generation_to_active()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17));
        await fixture.Facade.SetManagedAsync("main");
        var pending = await fixture.Facade.PendingManagedAsync("main");

        var confirmed = await fixture.Facade.ConfirmManagedAsync(
            "main", pending!.State.Revision, pending.Generation.Generation);

        confirmed.Mode.Should().Be(MinecraftJavaMode.Managed);
        confirmed.SelectedJavaPath.Should().Be(fixture.ManagedGeneration.ExecutableTarget);
        var state = await fixture.Managed!.GetAsync("main");
        state.Active.Should().Be(fixture.ManagedGeneration);
        state.Pending.Should().BeNull();
    }

    [Fact]
    public async Task Managed_operations_are_refused_when_no_managed_registry_is_wired()
    {
        var fixture = await Fixture.CreateAsync(new RecordingJavaLocator(17), managed: false);

        var act = () => fixture.Facade.SetManagedAsync("main");

        await act.Should().ThrowAsync<NotSupportedException>();
    }

    private sealed record Fixture(
        MemoryStore Store,
        MinecraftInstanceRegistry Registry,
        RecordingJavaLocator Locator,
        MinecraftJavaRuntimeFacade Facade,
        MinecraftManagedJavaRegistry? Managed,
        Re.Eco.Minecraft.Java.ManagedJavaGeneration ManagedGeneration)
    {
        public static async Task<Fixture> CreateAsync(
            RecordingJavaLocator locator, bool managed = true)
        {
            var store = new MemoryStore();
            var registry = new MinecraftInstanceRegistry(store);
            var instance = await registry.CreateAsync(
                new CreateMinecraftInstance("main", "Main", Fake.Version));
            var cache = Path.Combine(
                Path.GetTempPath(), "re.eco.minecraft.tests", Guid.NewGuid().ToString("n"));
            var engine = new MinecraftEngine(
                new HttpClient(new CannedHttp()),
                new FakeSource(new Fake().Component()),
                cache,
                locator);
            var generation = ManagedGenerationFor(instance.StorageRoot);
            var managedRegistry = managed
                ? new MinecraftManagedJavaRegistry(
                    store, registry, new SeededResolver(generation))
                : null;
            return new Fixture(
                store,
                registry,
                locator,
                new MinecraftJavaRuntimeFacade(registry, engine, managedRegistry),
                managedRegistry,
                generation);
        }

        private static Re.Eco.Minecraft.Java.ManagedJavaGeneration ManagedGenerationFor(string root)
        {
            const string generation = "abc123def456abc123def456";
            var generationTarget = $"{root}/runtime/{generation}";
            return new Re.Eco.Minecraft.Java.ManagedJavaGeneration(
                "adoptium",
                "temurin-17.0.10+7",
                17,
                generation,
                generationTarget,
                $"{generationTarget}/bin/java",
                0x1ED,
                Re.Eco.Minecraft.Java.ManagedJavaRecipeKind.TarGzip,
                1,
                [new Re.Vocab.Core.SourceDeclaration("net", "https://java.example/", "managed Java")],
                [
                    new Re.Eco.Minecraft.Java.ManagedJavaArtifact(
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
    }

    private sealed class SeededResolver(Re.Eco.Minecraft.Java.ManagedJavaGeneration generation)
        : Re.Eco.Minecraft.Java.IManagedJavaResolver
    {
        public Task<Re.Eco.Minecraft.Java.ManagedJavaGeneration> ResolveAsync(
            MinecraftInstance instance, CancellationToken ct = default) =>
            Task.FromResult(generation);
    }

    private sealed class RecordingJavaLocator(int inspectedMajor, string? discovered = null)
        : IJavaRuntimeLocator
    {
        public List<string> Inspected { get; } = [];
        public int Discoveries { get; private set; }
        public Action? OnInspect { get; init; }

        public Task<JavaRuntimeResult?> InspectAsync(
            string javaPath,
            CancellationToken ct = default)
        {
            Inspected.Add(javaPath);
            OnInspect?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<JavaRuntimeResult?>(Runtime(javaPath, inspectedMajor));
        }

        public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
            FindAsync(new JavaRequirement(), ct);

        public Task<JavaRuntimeResult?> FindAsync(
            JavaRequirement requirement,
            CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            Discoveries++;
            return Task.FromResult<JavaRuntimeResult?>(
                discovered is null ? null : Runtime(discovered, 17));
        }

        private static JavaRuntimeResult Runtime(string path, int major) => new()
        {
            JavaPath = path,
            Version = $"{major}.0.0",
            MajorVersion = major,
        };
    }
}
