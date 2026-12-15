using FluentAssertions;
using Re.Eco.Minecraft.Instances;

namespace Re.Eco.Minecraft.Tests.Instances;

public sealed class MinecraftDefaultsTests
{
    [Fact]
    public async Task Load_without_a_component_returns_the_built_in_defaults()
    {
        var defaults = await new MinecraftDefaultsRegistry(new MemoryStore()).LoadAsync();

        defaults.MinimumMemoryMiB.Should().Be(512);
        defaults.MaximumMemoryMiB.Should().Be(4096);
        defaults.Width.Should().Be(854);
        defaults.Height.Should().Be(480);
        defaults.Fullscreen.Should().BeFalse();
        defaults.ExtraJvmArguments.Should().BeEmpty();
        defaults.Java.Should().Be(new MinecraftJavaPolicy());
        defaults.ToLaunchSettings().Should().Be(new MinecraftLaunchSettings());
    }

    [Fact]
    public async Task Create_inherits_stored_defaults_when_the_request_omits_launch_and_java()
    {
        var store = new MemoryStore();
        await new MinecraftDefaultsRegistry(store).SaveAsync(new MinecraftDefaults
        {
            MinimumMemoryMiB = 1024,
            MaximumMemoryMiB = 8192,
            Width = 1280,
            Height = 720,
            Fullscreen = true,
            ExtraJvmArguments = ["-XX:+UseZGC", "-Dexample=true"],
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Managed),
        });

        var instance = await new MinecraftInstanceRegistry(store)
            .CreateAsync(new CreateMinecraftInstance("main", "Main", "1.20.1"));

        instance.Launch.MinimumMemoryMiB.Should().Be(1024);
        instance.Launch.MaximumMemoryMiB.Should().Be(8192);
        instance.Launch.Width.Should().Be(1280);
        instance.Launch.Height.Should().Be(720);
        instance.Launch.Fullscreen.Should().BeTrue();
        instance.Launch.ExtraJvmArguments.Should().Equal("-XX:+UseZGC", "-Dexample=true");
        instance.Java.Should().Be(new MinecraftJavaPolicy(MinecraftJavaMode.Managed));
        // The defaults are not a launch profile: an inherited instance still has no server, hooks,
        // environment variables, account or storage path taken from them.
        instance.Launch.ServerAddress.Should().BeNull();
        instance.Launch.PreLaunchCommand.Should().BeNull();
        instance.Launch.PostExitCommand.Should().BeNull();
        instance.Launch.EnvironmentVariables.Should().BeEmpty();
        instance.SelectedAccountId.Should().BeNull();
        instance.StorageRoot.Should().Be("eco.minecraft/instance/main");
    }

    [Fact]
    public async Task Explicit_create_launch_and_java_win_over_stored_defaults()
    {
        var store = new MemoryStore();
        await new MinecraftDefaultsRegistry(store).SaveAsync(new MinecraftDefaults
        {
            MinimumMemoryMiB = 1024,
            MaximumMemoryMiB = 8192,
            Width = 1280,
            Height = 720,
            Fullscreen = true,
            ExtraJvmArguments = ["-XX:+UseZGC"],
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Managed),
        });
        var launch = new MinecraftLaunchSettings(2048, 6144, 800, 600);
        var java = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, "/opt/java/bin/java");

        var instance = await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance(
                "main", "Main", "1.20.1", Java: java, Launch: launch));

        instance.Launch.Should().Be(launch);
        instance.Java.Should().Be(java);
    }

    [Fact]
    public async Task Only_the_omitted_half_is_inherited()
    {
        var store = new MemoryStore();
        await new MinecraftDefaultsRegistry(store).SaveAsync(new MinecraftDefaults
        {
            MinimumMemoryMiB = 1024,
            MaximumMemoryMiB = 8192,
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Managed),
        });
        var launch = new MinecraftLaunchSettings(2048, 4096, 800, 600);

        var instance = await new MinecraftInstanceRegistry(store).CreateAsync(
            new CreateMinecraftInstance("main", "Main", "1.20.1", Launch: launch));

        instance.Launch.Should().Be(launch);
        instance.Java.Should().Be(new MinecraftJavaPolicy(MinecraftJavaMode.Managed));
    }

    [Fact]
    public async Task Save_round_trips_the_whole_record()
    {
        var store = new MemoryStore();
        var registry = new MinecraftDefaultsRegistry(store);
        var java = Path.Combine(
            Path.GetTempPath(), "java", "bin",
            OperatingSystem.IsWindows() ? "java.exe" : "java");
        var defaults = new MinecraftDefaults
        {
            MinimumMemoryMiB = 1024,
            MaximumMemoryMiB = 8192,
            Width = 1280,
            Height = 720,
            Fullscreen = true,
            ExtraJvmArguments = ["-XX:+UseZGC"],
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, java),
        };

        var saved = await registry.SaveAsync(defaults);

        saved.Should().Be(defaults);
        (await new MinecraftDefaultsRegistry(store).LoadAsync()).Should().Be(defaults);
    }

    [Fact]
    public async Task Save_refuses_invalid_memory_window_jvm_and_java_values()
    {
        var registry = new MinecraftDefaultsRegistry(new MemoryStore());

        var inverted = () => registry.SaveAsync(new MinecraftDefaults
        {
            MinimumMemoryMiB = 8192,
            MaximumMemoryMiB = 4096,
        });
        var zeroWindow = () => registry.SaveAsync(new MinecraftDefaults { Width = 0 });
        var blankArgument = () => registry.SaveAsync(new MinecraftDefaults
        {
            ExtraJvmArguments = ["-XX:+UseZGC", "  "],
        });
        var explicitWithoutTarget = () => registry.SaveAsync(new MinecraftDefaults
        {
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit),
        });
        var targetOnAutomatic = () => registry.SaveAsync(new MinecraftDefaults
        {
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Automatic, "/opt/java/bin/java"),
        });
        var relativeTarget = () => registry.SaveAsync(new MinecraftDefaults
        {
            Java = new MinecraftJavaPolicy(MinecraftJavaMode.Explicit, "java/bin/java"),
        });

        await inverted.Should().ThrowAsync<ArgumentException>();
        await zeroWindow.Should().ThrowAsync<ArgumentException>();
        await blankArgument.Should().ThrowAsync<ArgumentException>();
        await explicitWithoutTarget.Should().ThrowAsync<ArgumentException>();
        await targetOnAutomatic.Should().ThrowAsync<ArgumentException>();
        await relativeTarget.Should().ThrowAsync<ArgumentException>();
    }
}
