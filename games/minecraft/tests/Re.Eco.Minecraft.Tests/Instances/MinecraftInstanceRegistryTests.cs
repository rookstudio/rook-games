using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftInstanceRegistryTests
{
    [Fact]
    public async Task Create_persists_complete_versioned_descriptor()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);

        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "fabric-main",
            "Main Fabric",
            "1.20.1",
            MinecraftLoader.Fabric("0.15.11"),
            SelectedAccountId: "account-one",
            DesiredModRevision: 3));

        created.StorageRoot.Should().Be("eco.minecraft/instance/fabric-main");
        // A materialized path becomes a classpath entry at launch, and the classpath separator is a
        // colon on Unix; a storage root carrying the kind's colon would split every entry in half
        // and the game would load nothing. The root must therefore stay free of it.
        created.StorageRoot.Should().NotContain(":",
            "the storage root is materialized into a path that becomes a Unix classpath entry");
        created.LayoutVersion.Should().Be(MinecraftInstance.CurrentLayoutVersion);
        created.Loader.Should().Be(new MinecraftLoader(WellKnownUids.Fabric, "0.15.11"));
        created.Install.Should().Be(new MinecraftInstallState());
        created.SelectedAccountId.Should().Be("account-one");
        created.DesiredModRevision.Should().Be(3);
        (await new MinecraftInstanceRegistry(store).GetAsync("fabric-main")).Should().Be(created);
    }

    [Fact]
    public async Task Create_persists_group_and_notes_and_blank_clears_them()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", Group: "Survival", Notes: "Keep 1.20.1"));

        created.Group.Should().Be("Survival");
        created.Notes.Should().Be("Keep 1.20.1");
        (await registry.GetAsync("main"))!.Group.Should().Be("Survival");

        var cleared = await registry.SetOrganizationAsync("main", "  ", notes: null);

        cleared.Group.Should().BeNull();
        cleared.Notes.Should().BeNull();
        cleared.StorageRoot.Should().Be(created.StorageRoot);
    }

    [Fact]
    public async Task SetOrganization_refuses_oversized_or_control_group_names()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var tooLong = () => registry.SetOrganizationAsync(
            "main", new string('x', 65), notes: null);
        var control = () => registry.SetOrganizationAsync("main", "bad\ngroup", notes: null);

        await tooLong.Should().ThrowAsync<ArgumentException>();
        await control.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Rename_changes_only_display_name_and_keeps_storage_root()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Before", "1.20.1"));

        var renamed = await registry.RenameAsync("main", "After");

        renamed.Should().Be(original with { DisplayName = "After" });
        renamed.StorageRoot.Should().Be(original.StorageRoot);
    }

    [Fact]
    public async Task SetVersion_changes_the_pin_clears_the_seal_and_keeps_user_state()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", MinecraftLoader.Fabric("0.15.11"))) with
        {
            Install = new MinecraftInstallState("2024-01-01T00:00:00Z"),
        };
        await store.SetAsync(
            new EntityRef(MinecraftInstance.ComponentId, original.Id), original);

        var updated = await registry.SetVersionAsync(
            "main", "1.21.1", MinecraftLoader.Fabric("0.16.9"));

        updated.GameVersion.Should().Be("1.21.1");
        updated.Loader.Should().Be(MinecraftLoader.Fabric("0.16.9"));
        updated.Install.Should().Be(new MinecraftInstallState());
        updated.StorageRoot.Should().Be(original.StorageRoot);
        updated.Launch.Should().Be(original.Launch);
        (await registry.GetAsync("main"))!.Should().Be(updated);
    }

    [Fact]
    public async Task SetVersion_to_vanilla_clears_the_loader()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance(
            "main", "Main", "1.20.1", MinecraftLoader.Forge("47.2.0")));

        var updated = await registry.SetVersionAsync("main", "1.21.1", loader: null);

        updated.Loader.Should().BeNull();
        updated.GameVersion.Should().Be("1.21.1");
    }

    [Fact]
    public async Task SetLaunch_persists_settings_and_keeps_other_fields()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var settings = original.Launch with
        {
            MinimumMemoryMiB = 1024,
            MaximumMemoryMiB = 8192,
            Width = 1280,
            Height = 720,
            ServerAddress = "mc.example.net",
            ServerPort = 25566,
            Fullscreen = true,
        };
        var updated = await registry.SetLaunchAsync("main", settings);

        updated.Should().Be(original with { Launch = settings });
        (await new MinecraftInstanceRegistry(store).GetAsync("main"))!
            .Launch.Should().Be(settings);
    }

    [Fact]
    public async Task SetLaunch_refuses_unordered_memory()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var act = () => registry.SetLaunchAsync(
            "main", new MinecraftLaunchSettings(MinimumMemoryMiB: 4096, MaximumMemoryMiB: 1024));

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SetLaunch_persists_extra_jvm_args_and_environment()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var settings = original.Launch with
        {
            ExtraJvmArguments = ["-XX:+UseZGC", "-Dfoo=bar"],
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MESA_GL_VERSION_OVERRIDE"] = "4.6",
            },
        };
        var updated = await registry.SetLaunchAsync("main", settings);

        updated.Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC", "-Dfoo=bar");
        updated.Launch.EnvironmentVariables.Should()
            .ContainKey("MESA_GL_VERSION_OVERRIDE").WhoseValue.Should().Be("4.6");
        (await new MinecraftInstanceRegistry(store).GetAsync("main"))!
            .Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC", "-Dfoo=bar");
    }

    [Fact]
    public async Task SetLaunch_persists_pre_and_post_hooks()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var settings = original.Launch with
        {
            PreLaunchCommand = "echo before",
            PostExitCommand = "echo after",
        };
        var updated = await registry.SetLaunchAsync("main", settings);

        updated.Launch.PreLaunchCommand.Should().Be("echo before");
        updated.Launch.PostExitCommand.Should().Be("echo after");
        var reloaded = (await new MinecraftInstanceRegistry(store).GetAsync("main"))!.Launch;
        reloaded.PreLaunchCommand.Should().Be("echo before");
        reloaded.PostExitCommand.Should().Be("echo after");
    }

    [Fact]
    public async Task SetLaunch_refuses_blank_hook()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var original = await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var act = () => registry.SetLaunchAsync(
            "main", original.Launch with { PreLaunchCommand = "   " });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task SetLaunch_refuses_blank_jvm_argument()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var original = await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var act = () => registry.SetLaunchAsync(
            "main", original.Launch with { ExtraJvmArguments = ["  "] });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData("BAD=NAME")]
    [InlineData("BAD NAME")]
    [InlineData("")]
    public async Task SetLaunch_refuses_malformed_environment_name(string name)
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var original = await registry.CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        var act = () => registry.SetLaunchAsync(
            "main",
            original.Launch with
            {
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { [name] = "x" },
            });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Duplicate_id_is_refused()
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        await registry.CreateAsync(new CreateMinecraftInstance("main", "One", "1.20.1"));

        var act = () => registry.CreateAsync(
            new CreateMinecraftInstance("main", "Two", "1.21"));

        await act.Should().ThrowAsync<MinecraftInstanceAlreadyExistsException>();
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("a/b")]
    [InlineData("UPPER")]
    [InlineData(".hidden")]
    [InlineData("")]
    public async Task Unsafe_instance_ids_are_refused(string id)
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var act = () => registry.CreateAsync(new CreateMinecraftInstance(id, "Name", "1.20.1"));
        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task Unsupported_loader_is_refused_exactly()
    {
        // Rift has no metadata source this launcher can resolve, so it is refused with a message
        // that names the loaders actually supported rather than a hardcoded list.
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var act = () => registry.CreateAsync(new CreateMinecraftInstance(
            "rift", "Rift", "1.13.2",
            new MinecraftLoader("org.dimdev.rift", "1.13.2")));
        await act.Should().ThrowAsync<ArgumentException>()
            .WithMessage("*Fabric, Quilt, Forge, NeoForge and LiteLoader*");
    }

    [Theory]
    [InlineData("org.quiltmc.quilt-loader")]
    [InlineData("net.minecraftforge")]
    [InlineData("net.neoforged")]
    [InlineData("com.mumfrey.liteloader")]
    public async Task Supported_loaders_are_accepted_and_pinned(string uid)
    {
        var registry = new MinecraftInstanceRegistry(new MemoryStore());
        var instance = await registry.CreateAsync(new CreateMinecraftInstance(
            "pinned", "Pinned", "1.20.1", new MinecraftLoader(uid, "1.2.3")));
        instance.Loader.Should().Be(new MinecraftLoader(uid, "1.2.3"));
    }

    [Fact]
    public async Task Selection_survives_registry_recreation_and_delete_clears_it()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);
        await registry.CreateAsync(new CreateMinecraftInstance("one", "One", "1.20.1"));
        await registry.CreateAsync(new CreateMinecraftInstance("two", "Two", "1.21"));
        await registry.SelectAsync("two");

        var restarted = new MinecraftInstanceRegistry(store);
        (await restarted.SelectedAsync())!.Id.Should().Be("two");
        (await restarted.ListAsync()).Select(instance => instance.Id).Should().Equal("one", "two");

        (await restarted.DeleteAsync("two")).Should().BeTrue();
        (await restarted.SelectedAsync()).Should().BeNull();
        (await restarted.DeleteAsync("two")).Should().BeFalse();
    }

    [Fact]
    public async Task Legacy_adoption_is_idempotent_and_keeps_the_old_root()
    {
        var store = new MemoryStore();
        var registry = new MinecraftInstanceRegistry(store);

        var first = await registry.AdoptLegacyAsync("1.20.1");
        var second = await registry.AdoptLegacyAsync("1.20.1");

        second.Should().Be(first);
        first.StorageRoot.Should().Be("1.20.1");
        first.AdoptedLegacyLayout.Should().BeTrue();
        store.SetCount.Should().Be(1);
    }
}

internal sealed class MemoryStore : IStore
{
    private readonly Dictionary<EntityRef, object> _values = [];
    public int SetCount { get; private set; }

    public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.TryGetValue(entity, out var value) ? value as T : null);
    }

    public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        _values[entity] = value;
        SetCount++;
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default) where T : class
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(_values.Remove(entity));
    }

    public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
        [EnumeratorCancellation] CancellationToken ct = default) where T : class
    {
        foreach (var (entity, value) in _values.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (value is T typed)
                yield return (entity, typed);
            await Task.CompletedTask;
        }
    }
}
