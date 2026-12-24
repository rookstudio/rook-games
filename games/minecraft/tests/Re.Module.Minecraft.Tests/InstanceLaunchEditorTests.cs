using System.Runtime.CompilerServices;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Product;

namespace Re.Module.Minecraft.Tests;

/// <summary>The native instance editor reads and writes one inspected instance's organization,
/// launch preferences and Java policy through the ecosystem's rules. A save is one validated
/// descriptor write, never touches the active selection or another instance, and invalid input
/// leaves the stored descriptor exactly as it was.</summary>
public sealed class InstanceLaunchEditorTests
{
    private static readonly string AbsoluteJava = Path.GetFullPath(
        Path.Combine("opt", "java", "bin", "java"));

    [Fact]
    public async Task Read_projects_current_settings_and_defaults()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var launch = new MinecraftLaunchSettings(
            MinimumMemoryMiB: 1024,
            MaximumMemoryMiB: 4096,
            Width: 1280,
            Height: 720,
            ServerAddress: "mc.example.net",
            ServerPort: 25566,
            Fullscreen: true)
        {
            ExtraJvmArguments = ["-XX:+UseG1GC", "-Dname=hello world"],
            EnvironmentVariables = new Dictionary<string, string> { ["TOKEN"] = "secret" },
            PreLaunchCommand = "echo pre",
            PostExitCommand = "echo post",
        };
        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha",
            "Alpha",
            "1.20.1",
            MinecraftLoader.Fabric("0.15.11"),
            "account-1",
            new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava, 21),
            launch,
            DesiredModRevision: 3,
            Pack: new MinecraftPackProvenance("mrpack", "proj", "1.0.0", "sha256", "Pack"),
            Group: "Friends",
            Notes: "Line one\nLine two"));

        InstanceLaunchEditor.Read(created).Should().Be(new EditorSettings(
            "Alpha",
            "Friends",
            "Line one\nLine two",
            1024,
            4096,
            1280,
            720,
            true,
            "mc.example.net",
            25566,
            string.Empty,
            "explicit",
            AbsoluteJava,
            "-XX:+UseG1GC\n-Dname=hello world"));

        var bare = await registry.CreateAsync(new CreateMinecraftInstance(
            "bare", "Bare", "1.21.1"));
        InstanceLaunchEditor.Read(bare).Should().Be(new EditorSettings(
            "Bare",
            string.Empty,
            string.Empty,
            512,
            4096,
            854,
            480,
            false,
            string.Empty,
            25565,
            string.Empty,
            "automatic",
            string.Empty,
            string.Empty));

        var discovered = created with
        {
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Discovered),
            Launch = launch with
            {
                ServerAddress = null,
                ServerPort = null,
                QuickPlayWorld = "My World",
            },
            Group = null,
            Notes = null,
        };
        var discoveredRead = InstanceLaunchEditor.Read(discovered);
        discoveredRead.JavaMode.Should().Be("automatic",
            "the editor only offers the three supported Java selection modes");
        discoveredRead.World.Should().Be("My World");
        discoveredRead.Group.Should().BeEmpty();
        discoveredRead.Notes.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_edits_only_the_target_instance_without_moving_selection()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var launch = new MinecraftLaunchSettings(
            MinimumMemoryMiB: 512,
            MaximumMemoryMiB: 2048,
            Width: 800,
            Height: 600,
            ServerAddress: "old.example.net",
            ServerPort: 25566)
        {
            ExtraJvmArguments = ["-Xmx1G"],
            EnvironmentVariables = new Dictionary<string, string> { ["TOKEN"] = "secret" },
            PreLaunchCommand = "echo before",
            PostExitCommand = "echo after",
        };
        var created = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha",
            "Alpha",
            "1.20.1",
            MinecraftLoader.Fabric("0.15.11"),
            "account-1",
            new MinecraftJavaPolicy(MinecraftJavaMode.Managed, null, 17),
            launch,
            DesiredModRevision: 5,
            Pack: new MinecraftPackProvenance("mrpack", "proj", "1.0.0", "sha256", "Pack"),
            Group: "Old",
            Notes: "Old note"));
        var original = created with
        {
            Components =
            [
                new MinecraftComponent
                {
                    Uid = "org.example.pin",
                    Version = "1.2.3",
                    Enabled = false,
                    Order = 42,
                },
            ],
            Install = new MinecraftInstallState("seal-1", "seal-2", 8),
        };
        await store.SetAsync(new EntityRef(MinecraftInstance.ComponentId, "alpha"), original);
        var beta = await registry.CreateAsync(new CreateMinecraftInstance(
            "beta", "Beta", "1.21.1", Group: "Keep"));
        await registry.SelectAsync("beta");
        store.Writes.Clear();

        var settings = InstanceLaunchEditor.Read(original) with
        {
            Name = "Alpha Renamed",
            Group = "New Group",
            Notes = "Updated\nnotes",
            MinMemory = 2048,
            MaxMemory = 6144,
            Width = 1600,
            Height = 900,
            Fullscreen = true,
            Server = "play.example.org",
            Port = 25567,
            World = string.Empty,
            Arguments = "-XX:+UseZGC\n-Dfoo=bar",
        };

        await InstanceLaunchEditor.SaveAsync(registry, original, settings, CancellationToken.None);

        MinecraftInstance saved = (await registry.GetAsync("alpha"))!;
        saved.Id.Should().Be(original.Id);
        saved.DisplayName.Should().Be("Alpha Renamed");
        saved.Group.Should().Be("New Group");
        saved.Notes.Should().Be("Updated\nnotes");
        saved.StorageRoot.Should().Be(original.StorageRoot);
        saved.GameVersion.Should().Be(original.GameVersion);
        saved.Loader.Should().Be(original.Loader);
        saved.SelectedAccountId.Should().Be(original.SelectedAccountId);
        saved.DesiredModRevision.Should().Be(original.DesiredModRevision);
        saved.Pack.Should().Be(original.Pack);
        saved.Components.Should().Equal(original.Components);
        saved.Install.Should().Be(original.Install);
        saved.Launch.MinimumMemoryMiB.Should().Be(2048);
        saved.Launch.MaximumMemoryMiB.Should().Be(6144);
        saved.Launch.Width.Should().Be(1600);
        saved.Launch.Height.Should().Be(900);
        saved.Launch.Fullscreen.Should().BeTrue();
        saved.Launch.ServerAddress.Should().Be("play.example.org");
        saved.Launch.ServerPort.Should().Be(25567);
        saved.Launch.QuickPlayWorld.Should().BeNull();
        saved.Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC", "-Dfoo=bar");
        saved.Java.Should().Be(original.Java,
            "an unchanged managed Java selection keeps its inspected required-major hint");
        saved.Launch.EnvironmentVariables.Should().ContainKey("TOKEN").WhoseValue.Should().Be("secret");
        saved.Launch.PreLaunchCommand.Should().Be("echo before");
        saved.Launch.PostExitCommand.Should().Be("echo after");

        (await registry.SelectedAsync()).Should().Be(beta);
        (await registry.GetAsync("beta")).Should().Be(beta);
        store.Writes.Should().ContainSingle()
            .Which.Should().Be(new EntityRef(MinecraftInstance.ComponentId, "alpha"));
    }

    [Fact]
    public async Task Save_clears_optional_fields_and_switches_join_mode()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var launch = new MinecraftLaunchSettings(
            MinimumMemoryMiB: 1024,
            MaximumMemoryMiB: 4096,
            Width: 1280,
            Height: 720,
            ServerAddress: "old.example.net",
            ServerPort: 25566,
            Fullscreen: true)
        {
            ExtraJvmArguments = ["-Xmx2G"],
            EnvironmentVariables = new Dictionary<string, string> { ["TOKEN"] = "secret" },
            PreLaunchCommand = "echo before",
            PostExitCommand = "echo after",
        };
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha",
            "Alpha",
            "1.20.1",
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava, 21),
            Launch: launch,
            Group: "Friends",
            Notes: "Keep notes"));
        store.Writes.Clear();

        var cleared = InstanceLaunchEditor.Read(original) with
        {
            Group = "   ",
            Notes = string.Empty,
            Server = string.Empty,
            Port = 25565,
            World = "My World",
            JavaMode = "automatic",
            JavaPath = AbsoluteJava,
            Arguments = " \r\n \n",
            Fullscreen = false,
        };
        await InstanceLaunchEditor.SaveAsync(registry, original, cleared, CancellationToken.None);

        MinecraftInstance afterClear = (await registry.GetAsync("alpha"))!;
        afterClear.Group.Should().BeNull();
        afterClear.Notes.Should().BeNull();
        afterClear.Launch.ServerAddress.Should().BeNull();
        afterClear.Launch.ServerPort.Should().BeNull();
        afterClear.Launch.QuickPlayWorld.Should().Be("My World");
        afterClear.Launch.ExtraJvmArguments.Should().BeEmpty();
        afterClear.Launch.Fullscreen.Should().BeFalse();
        afterClear.Java.Should().Be(new MinecraftJavaPolicy(MinecraftJavaMode.Automatic));
        afterClear.Launch.EnvironmentVariables.Should().ContainKey("TOKEN").WhoseValue.Should().Be("secret");
        afterClear.Launch.PreLaunchCommand.Should().Be("echo before");
        afterClear.Launch.PostExitCommand.Should().Be("echo after");
        afterClear.StorageRoot.Should().Be(original.StorageRoot);

        var toServer = InstanceLaunchEditor.Read(afterClear) with
        {
            Server = "play.example.org",
            Port = 25566,
            World = string.Empty,
        };
        await InstanceLaunchEditor.SaveAsync(registry, afterClear, toServer, CancellationToken.None);

        MinecraftInstance afterSwitch = (await registry.GetAsync("alpha"))!;
        afterSwitch.Launch.QuickPlayWorld.Should().BeNull();
        afterSwitch.Launch.ServerAddress.Should().Be("play.example.org");
        afterSwitch.Launch.ServerPort.Should().Be(25566);
        afterSwitch.Launch.EnvironmentVariables.Should().ContainKey("TOKEN").WhoseValue.Should().Be("secret");
    }

    [Fact]
    public async Task Save_refuses_invalid_input_without_writing_anything()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha",
            "Alpha",
            "1.20.1",
            MinecraftLoader.Fabric("0.15.11"),
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava, 21),
            Launch: new MinecraftLaunchSettings(
                MinimumMemoryMiB: 1024,
                MaximumMemoryMiB: 4096,
                Width: 1280,
                Height: 720,
                ServerAddress: "old.example.net",
                ServerPort: 25566,
                Fullscreen: true),
            Group: "Friends",
            Notes: "Note"));
        store.Writes.Clear();
        var valid = InstanceLaunchEditor.Read(original);

        var invalid = new (string Why, EditorSettings Settings)[]
        {
            ("blank name", valid with { Name = "   " }),
            ("oversized name", valid with { Name = new string('n', 129) }),
            ("control in name", valid with { Name = "bad\nname" }),
            ("oversized group", valid with { Group = new string('g', 65) }),
            ("control in group", valid with { Group = "bad\ngroup" }),
            ("oversized notes", valid with { Notes = new string('n', 4097) }),
            ("NUL in notes", valid with { Notes = "note\0text" }),
            ("zero minimum memory", valid with { MinMemory = 0, MaxMemory = 0 }),
            ("maximum below minimum", valid with { MinMemory = 2048, MaxMemory = 1024 }),
            ("zero width", valid with { Width = 0 }),
            ("negative height", valid with { Height = -1 }),
            ("unknown Java mode", valid with { JavaMode = "discovered" }),
            ("blank Java mode", valid with { JavaMode = "   " }),
            ("explicit with blank path", valid with { JavaMode = "explicit", JavaPath = "  " }),
            ("explicit relative path", valid with
            {
                JavaMode = "explicit", JavaPath = "java/bin/java",
            }),
            ("explicit control path", valid with
            {
                JavaMode = "explicit", JavaPath = AbsoluteJava + "\0x",
            }),
            ("negative port", valid with { Port = -1 }),
            ("port too large", valid with { Port = 65536 }),
            ("invalid port with no server", valid with { Server = "", Port = -1 }),
            ("whitespace server", valid with { Server = "bad server", World = "" }),
            ("path in server", valid with { Server = "host/path", World = "" }),
            ("quick play path", valid with { World = "../saves" }),
            ("quick play dot segment", valid with { World = ".." }),
            ("both join modes", valid with { Server = "play.example.org", World = "World" }),
            ("NUL in JVM arguments", valid with { Arguments = "-Xmx2G\n-Dbad\0token" }),
        };

        foreach (var (why, settings) in invalid)
        {
            var before = await registry.GetAsync("alpha");
            var act = () => InstanceLaunchEditor.SaveAsync(
                registry, original, settings, CancellationToken.None);

            var assertion = await act.Should().ThrowAsync<SurfaceEditException>(why);
            assertion.Which.Code.Should().Be(SurfaceErrorCodes.SurfaceEditRejected, why);
            assertion.Which.Message.Should().NotBeNullOrWhiteSpace(why);
            assertion.Which.Message.Length.Should().BeLessOrEqualTo(256, why);
            assertion.Which.Message.Should().NotContain(AbsoluteJava, why);
            assertion.Which.Message.Should().NotContain("java/bin/java", why);
            store.Writes.Should().BeEmpty(why);
            (await registry.GetAsync("alpha")).Should().Be(before, why);
        }
    }

    [Fact]
    public async Task Save_parses_arguments_one_token_per_line_and_clears_blanks()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha", "Alpha", "1.20.1"));
        var settings = InstanceLaunchEditor.Read(original) with
        {
            Arguments = "  -Xms1G  \r\n\r\n-Dproperty=hello world\r  \n\t-Dflag\t\n",
        };

        await InstanceLaunchEditor.SaveAsync(registry, original, settings, CancellationToken.None);

        MinecraftInstance saved = (await registry.GetAsync("alpha"))!;
        saved.Launch.ExtraJvmArguments.Should().Equal(
            "-Xms1G",
            "-Dproperty=hello world",
            "-Dflag");
        var readBack = InstanceLaunchEditor.Read(saved);
        readBack.Arguments.Should().Be("-Xms1G\n-Dproperty=hello world\n-Dflag");

        await InstanceLaunchEditor.SaveAsync(
            registry,
            saved,
            readBack with { Arguments = "-Xms1G\n-Dproperty=hello world\n-Dflag" },
            CancellationToken.None);
        (await registry.GetAsync("alpha"))!.Launch.ExtraJvmArguments.Should().Equal(
            "-Xms1G",
            "-Dproperty=hello world",
            "-Dflag");

        var clear = InstanceLaunchEditor.Read(saved) with { Arguments = "\n \r\n\t" };
        await InstanceLaunchEditor.SaveAsync(registry, saved, clear, CancellationToken.None);

        MinecraftInstance cleared = (await registry.GetAsync("alpha"))!;
        cleared.Launch.ExtraJvmArguments.Should().BeEmpty();
        InstanceLaunchEditor.Read(cleared).Arguments.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_handles_java_modes_paths_and_required_major_hint()
    {
        var store = new CountingStore();
        var registry = new MinecraftInstanceRegistry(store);
        var original = await registry.CreateAsync(new CreateMinecraftInstance(
            "alpha", "Alpha", "1.20.1"));
        var settings = InstanceLaunchEditor.Read(original);

        await InstanceLaunchEditor.SaveAsync(
            registry, original, settings with { JavaMode = "managed" }, CancellationToken.None);
        MinecraftInstance managed = (await registry.GetAsync("alpha"))!;
        managed.Java.Should().Be(new MinecraftJavaPolicy(MinecraftJavaMode.Managed));

        await InstanceLaunchEditor.SaveAsync(
            registry,
            managed,
            InstanceLaunchEditor.Read(managed) with
            {
                JavaMode = "  Explicit  ",
                JavaPath = AbsoluteJava,
            },
            CancellationToken.None);
        MinecraftInstance explicitJava = (await registry.GetAsync("alpha"))!;
        explicitJava.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava));

        var withHint = explicitJava with
        {
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava, 21),
        };
        await store.SetAsync(new EntityRef(MinecraftInstance.ComponentId, "alpha"), withHint);
        await InstanceLaunchEditor.SaveAsync(
            registry,
            withHint,
            InstanceLaunchEditor.Read(withHint) with { MinMemory = 2048, MaxMemory = 4096 },
            CancellationToken.None);
        MinecraftInstance keptHint = (await registry.GetAsync("alpha"))!;
        keptHint.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava, 21),
            "an unchanged Java selection keeps the inspection hint");

        await InstanceLaunchEditor.SaveAsync(
            registry,
            keptHint,
            InstanceLaunchEditor.Read(keptHint) with { JavaPath = AbsoluteJava + "2" },
            CancellationToken.None);
        (await registry.GetAsync("alpha"))!.Java.Should().Be(
            new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, AbsoluteJava + "2"),
            "changing the explicit path drops the old runtime's hint");

        MinecraftInstance current = (await registry.GetAsync("alpha"))!;
        await InstanceLaunchEditor.SaveAsync(
            registry,
            current,
            InstanceLaunchEditor.Read(current) with
            {
                JavaMode = "automatic",
                JavaPath = AbsoluteJava,
            },
            CancellationToken.None);
        MinecraftInstance automatic = (await registry.GetAsync("alpha"))!;
        automatic.Java.Should().Be(new MinecraftJavaPolicy(MinecraftJavaMode.Automatic),
            "a non-explicit mode clears any stored path and stale requirement");
    }

    private sealed class CountingStore : IStore
    {
        private readonly Dictionary<EntityRef, object> _values = [];

        public List<EntityRef> Writes { get; } = [];

        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(
                _values.TryGetValue(entity, out var value) ? value as T : null);
        }

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class
        {
            ct.ThrowIfCancellationRequested();
            _values[entity] = value;
            Writes.Add(entity);
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_values.Remove(entity));
        }

        public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            [EnumeratorCancellation] CancellationToken ct = default)
            where T : class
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
}
