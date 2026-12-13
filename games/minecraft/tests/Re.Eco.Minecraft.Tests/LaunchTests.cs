using FluentAssertions;
using Re.Abi;
using Re.Eco.Minecraft.Instances;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Engine.Abstractions.Java;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft.Tests;

/// <summary>ReLib remains the Minecraft process authority: it resolves and merges the profile,
/// chooses the launch tier and hands exactly one assembled request to the platform
/// starter.</summary>
public sealed class LaunchTests
{
    [Fact]
    public async Task ReLibOwnsAssemblyAndCallsThePlatformStarterExactlyOnce()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchAsync(starter);

        outcome.Successful.Should().BeTrue();
        starter.Calls.Should().Be(1);
        starter.Request.Should().NotBeNull();
        var request = starter.Request!;
        request.Executable.Should().Be("/test/java");
        request.WorkingArea.Should().Be(Fake.Version);
        request.WaitForExit.Should().BeTrue();
        request.Ownership.Should().Be(ProcessOwnership.Platform);
        request.Arguments.Should().Contain("net.minecraft.client.main.Main");
        request.Arguments.Should().ContainInOrder(
            "--username", "Test_Player",
            "--uuid", "a33ac9aa-13a8-3009-a068-bb1380a2d0b0",
            "--accessToken", "0",
            "--userType", "legacy");

        request.Arguments.Should().Contain("-cp");
        var classpath = request.Arguments.ToList();
        var index = classpath.IndexOf("-cp");
        classpath[index + 1].Should().Contain("${re_libraries}");
        classpath[index + 1].Should().Contain("${re_client}");
        request.Areas.Values.Should().Contain(Fake.Version + "/libraries");
        request.Areas.Values.Should().Contain(Fake.Version + "/assets");
        request.Areas.Values.Should().ContainSingle(
            area => area.StartsWith(Fake.Version + "/natives/", StringComparison.Ordinal));
        request.Areas.Values.Should().Contain(Layout.ClientJar(Fake.Version, Fake.Version));
    }

    [Fact]
    public async Task MicrosoftIdentityBuildsReLibContextWithProfileAndAccessTokenPlaceholder()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();
        const string profileId = "12345678-1234-5678-9abc-def012345678";

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(LaunchIdentity.Named($"msa|Valid_Player|{profileId}")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder(
            "--username", "Valid_Player",
            "--uuid", profileId,
            "--accessToken", "${re_minecraft_access_token}",
            "--userType", "msa");
    }

    [Fact]
    public async Task ElyByIdentityBuildsReLibContextWithProfileAndAccessTokenPlaceholder()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();
        const string profileId = "12345678-1234-5678-9abc-def012345678";

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(LaunchIdentity.Named($"elyby|Valid_Player|{profileId}")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder(
            "--username", "Valid_Player",
            "--uuid", profileId,
            "--accessToken", "${re_minecraft_access_token}",
            "--userType", "elyby");
    }

    [Fact]
    public async Task ElyByIdentityNormalizesADashlessProfileUuid()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(
                LaunchIdentity.Named("elyby|Valid_Player|123456781234567890abcdef01234567")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder(
            "--username", "Valid_Player",
            "--uuid", "12345678-1234-5678-90ab-cdef01234567",
            "--userType", "elyby");
    }

    [Fact]
    public async Task OfflineIdentityWithStoredUuidUsesItInsteadOfTheNameDerivedOne()
    {
        // A stored per-consumer UUID is the player's durable profile: the launch must honour it
        // rather than re-deriving a different UUID from the display name.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();
        const string stored = "12345678-1234-5678-90ab-cdef01234567";

        var outcome = await eco.LaunchAsync(
            starter, new LaunchRequest(LaunchIdentity.Named($"offline|Test_Player|{stored}")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder("--uuid", stored);
        starter.Request!.Arguments.Should().ContainInOrder(
            "--username", "Test_Player",
            "--accessToken", "0",
            "--userType", "legacy");
    }

    [Fact]
    public async Task DemoIdentityAddsTheOfficialDemoFlagAndUsesTheLegacyToken()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(LaunchIdentity.Named("demo|Demo_Player"), Offline: true));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().Contain("--demo");
        starter.Request.Arguments.Should().ContainInOrder(
            "--username", "Demo_Player",
            "--accessToken", "0",
            "--userType", "legacy");
    }

    [Fact]
    public async Task QuickPlayWorldAddsTheSingleplayerFlag()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "quick", "Quick", Fake.Version,
            Launch: new MinecraftLaunchSettings { QuickPlayWorld = "My World" }));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder(
            "--quickPlaySingleplayer", "My World");
        starter.Request!.Arguments.Should().NotContain("--quickPlayMultiplayer");
    }

    [Fact]
    public async Task OfflineLaunchOfAnOnlineIdentityUsesTheOfflineUuidAndLegacyToken()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();
        const string profileId = "12345678-1234-5678-9abc-def012345678";

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(
                LaunchIdentity.Named($"msa|Test_Player|{profileId}"), Offline: true));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().ContainInOrder(
            "--username", "Test_Player",
            "--uuid", MinecraftLaunch.OfflineUuid("Test_Player"),
            "--accessToken", "0",
            "--userType", "legacy");
    }

    [Theory]
    [InlineData("msa|ab|12345678-1234-5678-9abc-def012345678")]
    [InlineData("msa|invalid-name|12345678-1234-5678-9abc-def012345678")]
    [InlineData("msa|Valid_Player|not-a-uuid")]
    [InlineData("elyby|ab|12345678-1234-5678-9abc-def012345678")]
    [InlineData("elyby|invalid-name|12345678-1234-5678-9abc-def012345678")]
    [InlineData("elyby|Valid_Player|not-a-uuid")]
    public async Task EncodedOnlineIdentityValidatesProfileUuidAndName(string identity)
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();

        var launch = () => eco.LaunchAsync(starter, new LaunchRequest(LaunchIdentity.Named(identity)));

        await launch.Should().ThrowAsync<InvalidOperationException>();
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ProcessSpecCarriesTheApprovedSecretsMap()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();
        var subject = new EntityRef(MinecraftPlugin.Kind, Fake.Version);
        var request = new LaunchRequest(
            LaunchIdentity.Named("msa|Valid_Player|12345678-1234-5678-9abc-def012345678"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);
        IReadOnlyDictionary<string, SecretRef> approvedSecrets =
            new Dictionary<string, SecretRef>(StringComparer.Ordinal)
            {
                ["${re_minecraft_access_token}"] = new("approved-access-token"),
            };
        var approved = description with { Secrets = approvedSecrets };

        var outcome = await eco.Launch.StartAsync(
            subject, request, approved, starter, CancellationToken.None);

        outcome.Successful.Should().BeTrue();
        starter.Request!.Secrets.Should().BeSameAs(approvedSecrets);
    }

    [Fact]
    public async Task ProcessSpecEnvironmentComesFromTheApprovedDescription()
    {
        // The description is the one environment a preview shows and a launch applies. StartAsync
        // hands exactly that approved map to the process; the environment is not a channel the
        // instance can change after consent.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "env", "Env", Fake.Version,
            Launch: new MinecraftLaunchSettings() with
            {
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["INSTANCE_ENV"] = "from-instance",
                },
            }));
        var starter = new RecordingStarter();
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);
        description.Environment.Should().ContainKey("INSTANCE_ENV")
            .WhoseValue.Should().Be("from-instance");

        var approved = description with
        {
            // Rebuilt maps, not the preview's instances: approval compares content, so an equal
            // dictionary is the same consent.
            Areas = new Dictionary<string, string>(description.Areas, StringComparer.Ordinal),
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["INSTANCE_ENV"] = "from-instance",
            },
        };
        var outcome = await eco.Launch.StartAsync(
            subject, request, approved, starter, CancellationToken.None);

        outcome.Successful.Should().BeTrue();
        starter.Request!.Environment.Should().BeEquivalentTo(approved.Environment);
    }

    [Fact]
    public async Task EnvironmentChangedAfterPreviewIsRefusedBeforeTheStarter()
    {
        // The approved environment is authoritative, not the instance re-read at start: a setting
        // edited after the surface showed it must not reach the game, so the launch is refused.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "env", "Env", Fake.Version,
            Launch: new MinecraftLaunchSettings() with
            {
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["INSTANCE_ENV"] = "previewed",
                },
            }));
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);

        await RegistryOf(eco).SetLaunchAsync(
            instance.Id,
            instance.Launch with
            {
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["INSTANCE_ENV"] = "changed-after-preview",
                },
            });

        var starter = new RecordingStarter();
        var start = () => eco.Launch.StartAsync(
            subject, request, description, starter, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*environment*INSTANCE_ENV*preview*");
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ApprovedEnvironmentCannotAddAVariableTheInstanceDoesNotHave()
    {
        // The approved map is verified against the instance; a surface cannot widen consent by
        // adding a variable the preview never showed.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var subject = new EntityRef(MinecraftPlugin.Kind, Fake.Version);
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);
        var approved = description with
        {
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["UNAPPROVED_ENV"] = "injected",
            },
        };
        var starter = new RecordingStarter();

        var start = () => eco.Launch.StartAsync(
            subject, request, approved, starter, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*environment*UNAPPROVED_ENV*preview*");
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ActiveModsChangedAfterPreviewAreRefusedBeforeTheStarter()
    {
        // The mod generation is part of the approved areas: activating a mod after the preview is
        // a different launch and must be previewed again rather than silently loaded.
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);
        description.Areas.Should().NotContainKey("${re_mods}");

        var pending = await eco.PrepareModAsync(instance.Id, Fake.ModArtifact("sodium"));
        await eco.ConfirmModAsync(instance.Id, pending.Lock.Revision, pending.Recipe.Generation);
        var starter = new RecordingStarter();

        var start = () => eco.Launch.StartAsync(
            subject, request, description, starter, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*areas*re_mods*preview*");
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ApprovedWorkingAreaThatNoLongerMatchesIsRefusedBeforeTheStarter()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var subject = new EntityRef(MinecraftPlugin.Kind, Fake.Version);
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"));
        var description = await eco.Launch.DescribeAsync(
            subject, request, CancellationToken.None);
        var approved = description with { WorkingArea = description.WorkingArea + "-moved" };
        var starter = new RecordingStarter();

        var start = () => eco.Launch.StartAsync(
            subject, request, approved, starter, CancellationToken.None);

        await start.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*working area*moved*preview*");
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task NamedFabricInstanceLaunchesMergedProfileFromItsDescriptorStorageRoot()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        starter.Calls.Should().Be(1);
        var request = starter.Request!;
        request.Arguments.Should().Contain("net.fabricmc.loader.impl.launch.knot.KnotClient");
        request.WorkingArea.Should().Be(instance.StorageRoot);
        request.Areas.Values.Should().Contain(instance.StorageRoot + "/libraries");
        request.Areas.Values.Should().Contain(instance.StorageRoot + "/assets");
        request.Areas.Values.Should().Contain(
            Layout.ClientJar(instance.StorageRoot, Fake.Version));
        request.Areas.Values.Should().OnlyContain(area =>
            area == instance.StorageRoot
            || area.StartsWith(instance.StorageRoot + "/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AFabricInstanceNamesItsActiveModGenerationToTheLoader()
    {
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        var pending = await eco.PrepareModAsync(instance.Id, Fake.ModArtifact("sodium"));
        await eco.ConfirmModAsync(instance.Id, pending.Lock.Revision, pending.Recipe.Generation);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        var generation = Layout.ModGeneration(instance.StorageRoot, pending.Recipe.Generation);

        // The directory the loader is pointed at is the parent of every file the confirmed plan
        // wrote: if these two ever diverge, a complete install loads nothing and says nothing.
        pending.Recipe.Items.Should().OnlyContain(item =>
            item.Target.StartsWith(
                Re.Eco.Minecraft.Mods.ModGeneration.Directory(pending.Recipe.Generation) + "/",
                StringComparison.Ordinal));
        starter.Request!.Areas.Should().Contain("${re_mods}", generation);
        starter.Request!.Arguments.Should().Contain("-Dfabric.addMods=${re_mods}");
    }

    [Fact]
    public async Task AQuiltInstanceNamesItsActiveModGenerationUnderQuiltsOwnProperty()
    {
        // Quilt delivers the same content-addressed generation as Fabric, but reads it from
        // loader.addMods rather than fabric.addMods: a launcher that named Fabric's property would
        // load nothing on Quilt and say nothing.
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.QuiltComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "quilt", "Quilt", Fake.Version, MinecraftLoader.Quilt("0.26.0")));
        var pending = await eco.PrepareModAsync(
            instance.Id, Fake.ModArtifact("sodium", loader: "quilt"));
        await eco.ConfirmModAsync(instance.Id, pending.Lock.Revision, pending.Recipe.Generation);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        var generation = Layout.ModGeneration(instance.StorageRoot, pending.Recipe.Generation);
        starter.Request!.Areas.Should().Contain("${re_mods}", generation);
        starter.Request!.Arguments.Should().Contain("-Dloader.addMods=${re_mods}");
        starter.Request!.Arguments.Should().NotContain(argument =>
            argument.StartsWith("-Dfabric.addMods", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnUnconfirmedModGenerationIsNotLoaded()
    {
        // A pending revision may not be on disk yet, so a launch that read it would load a set
        // nobody has confirmed; it must name no mods at all rather than name a half-written tree.
        var version = new Fake();
        await using var eco = await Ecosystem.StartAsync(
            [version.Component(), Fake.FabricComponent()], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "fabric", "Fabric", Fake.Version, MinecraftLoader.Fabric("0.15.11")));
        await eco.PrepareModAsync(instance.Id, Fake.ModArtifact("sodium"));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Areas.Should().NotContainKey("${re_mods}");
        starter.Request!.Arguments.Should().NotContain(argument =>
            argument.StartsWith("-Dfabric.addMods", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstanceLaunchSettingsBecomeHeapAndWindowArguments()
    {
        // The settings are stored on the instance and must actually reach the JVM: memory as the
        // heap bounds, the window and the auto-join server as the game's own flags. Before this was
        // wired the launcher handed ReLib null options and a person's configured memory was ignored.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "tuned", "Tuned", Fake.Version,
            Launch: new MinecraftLaunchSettings(
                MinimumMemoryMiB: 1024,
                MaximumMemoryMiB: 8192,
                Width: 1280,
                Height: 720,
                ServerAddress: "mc.example.net",
                ServerPort: 25566,
                Fullscreen: true)));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        var arguments = starter.Request!.Arguments;
        arguments.Should().Contain("-Xms1024M");
        arguments.Should().Contain("-Xmx8192M");
        arguments.Should().ContainInOrder("--width", "1280");
        arguments.Should().ContainInOrder("--height", "720");
        arguments.Should().Contain("--fullscreen");

        // 1.20.1 is a Quick Play client: it reads one host:port argument, not the pair 1.20 removed.
        arguments.Should().ContainInOrder("--quickPlayMultiplayer", "mc.example.net:25566");
        arguments.Should().NotContain("--server");
        arguments.Should().NotContain("--port");
    }

    [Fact]
    public async Task PerLaunchJoinAddressOverridesInstanceSettings()
    {
        // Netplay supplies the proxy address per launch. It must win over the instance's own
        // auto-join setting without rewriting that durable setting.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "party", "Party", Fake.Version,
            Launch: new MinecraftLaunchSettings(ServerAddress: "old.example.net", ServerPort: 25566)));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id,
            starter,
            new LaunchRequest(
                LaunchIdentity.Named("Test_Player"),
                ServerAddress: "127.0.0.1",
                ServerPort: 54321));

        outcome.Successful.Should().BeTrue();
        var arguments = starter.Request!.Arguments;
        arguments.Should().ContainInOrder("--quickPlayMultiplayer", "127.0.0.1:54321");
        arguments.Should().NotContain("old.example.net:25566");
    }

    [Fact]
    public async Task PerLaunchAddressWithoutPortDoesNotBorrowInstancePort()
    {
        // The address and port are one selection. If a surface supplies only a new address, the
        // instance's old port must not be appended to it as if the two belonged together.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "party-port", "Party", Fake.Version,
            Launch: new MinecraftLaunchSettings(ServerAddress: "old.example.net", ServerPort: 25566)));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id,
            starter,
            new LaunchRequest(
                LaunchIdentity.Named("Test_Player"),
                ServerAddress: "127.0.0.1"));

        outcome.Successful.Should().BeTrue();
        var arguments = starter.Request!.Arguments;
        arguments.Should().ContainInOrder("--quickPlayMultiplayer", "127.0.0.1");
        arguments.Should().NotContain("127.0.0.1:25566");
    }

    [Fact]
    public async Task PreQuickPlayVersionsKeepTheLegacyServerAndPortFlags()
    {
        // --server/--port were removed in 1.20 (23w14a). A 1.19.4 client still reads them, and the
        // modern flag on it would be ignored, so the join flag shape must follow the game version.
        var version = new Fake();
        var old = version.Component() with { Version = "1.19.4" };
        await using var eco = await Ecosystem.StartAsync([old], version);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "legacy", "Legacy", "1.19.4",
            Launch: new MinecraftLaunchSettings(
                ServerAddress: "mc.example.net",
                ServerPort: 25566)));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        var arguments = starter.Request!.Arguments;
        arguments.Should().ContainInOrder("--server", "mc.example.net", "--port", "25566");
        arguments.Should().NotContain("--quickPlayMultiplayer");
    }

    [Fact]
    public async Task InstanceExtraJvmArgumentsAndEnvironmentReachTheProcess()
    {
        // Extra JVM arguments ride the context's single extra-argument slot into the command line,
        // after the heap bounds so a user value can override a default; the environment is not an
        // argument at all and must reach the supervised process through ProcessSpec.Environment.
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "tuned", "Tuned", Fake.Version,
            Launch: new MinecraftLaunchSettings(MaximumMemoryMiB: 8192) with
            {
                ExtraJvmArguments = ["-XX:+UseZGC", "-Dfoo=bar"],
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["MESA_GL_VERSION_OVERRIDE"] = "4.6",
                },
            }));
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Arguments.Should().Contain("-XX:+UseZGC");
        starter.Request!.Arguments.Should().Contain("-Dfoo=bar");
        starter.Request!.Environment.Should()
            .ContainKey("MESA_GL_VERSION_OVERRIDE").WhoseValue.Should().Be("4.6");
    }

    [Fact]
    public async Task ConfiguredHooksAreSurfacedAsPlatformShellStepsWithACaveat()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "hooked", "Hooked", Fake.Version,
            Launch: new MinecraftLaunchSettings() with
            {
                PreLaunchCommand = "echo before",
                PostExitCommand = "echo after",
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["HOOK_ENV"] = "1",
                },
            }));
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);

        var description = await eco.Launch.DescribeAsync(
            subject, new LaunchRequest(LaunchIdentity.Named("Test_Player")), CancellationToken.None);

        var shell = OperatingSystem.IsWindows() ? "cmd" : "/bin/sh";
        description.PreLaunch.Should().ContainSingle();
        var pre = description.PreLaunch![0];
        pre.Executable.Should().Contain(shell);
        pre.Arguments.Should().Equal(
            OperatingSystem.IsWindows() ? "/c" : "-c", "echo before");
        pre.WorkingArea.Should().Be(instance.StorageRoot);
        pre.Environment.Should().ContainKey("HOOK_ENV").WhoseValue.Should().Be("1");

        description.PostExit.Should().ContainSingle();
        description.PostExit![0].Arguments.Should().Equal(
            OperatingSystem.IsWindows() ? "/c" : "-c", "echo after");

        // A hook carries no launch secret, and the launch honestly says a hook is not sandboxed.
        description.PreLaunch![0].Environment.Should().NotContainKey("${re_minecraft_access_token}");
        description.Environment.Should().ContainKey("HOOK_ENV").WhoseValue.Should().Be("1");
        description.Caveat.Should().Contain("not sandboxed");
    }

    [Fact]
    public async Task NoHooksStillCarryTheExactReLibCommandAndItsCaveat()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var subject = new EntityRef(MinecraftPlugin.Kind, Fake.Version);

        var description = await eco.Launch.DescribeAsync(
            subject, new LaunchRequest(LaunchIdentity.Named("Test_Player")), CancellationToken.None);

        description.PreLaunch.Should().BeNull();
        description.PostExit.Should().BeNull();
        description.Arguments.Should().Contain("net.minecraft.client.main.Main");
        description.Arguments.Should().Contain("--username");
        description.Caveat.Should().Contain("exact JVM invocation")
            .And.Contain("preview the launch again");
    }

    [Fact]
    public async Task ExplicitCompatibleJavaIsTheOneReLibHandsToThePlatform()
    {
        var locator = new RecordingJavaLocator(17);
        await using var eco = await Ecosystem.StartAsync(new Fake(), locator, javaTarget: null);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchAsync(
            starter,
            new LaunchRequest(LaunchIdentity.Named("Test_Player"), "/chosen/java"));

        outcome.Successful.Should().BeTrue();
        locator.Inspected.Should().Equal("/chosen/java", "/chosen/java");
        locator.Discoveries.Should().Be(0, "an explicit target never falls back to discovery");
        starter.Request!.Executable.Should().Be("/chosen/java");
    }

    [Fact]
    public async Task MissingExplicitJavaUsesStrictReLibDiscovery()
    {
        var locator = new RecordingJavaLocator(17, "/discovered/java");
        await using var eco = await Ecosystem.StartAsync(new Fake(), locator, javaTarget: null);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchAsync(starter);

        outcome.Successful.Should().BeTrue();
        locator.Discoveries.Should().Be(1);
        starter.Request!.Executable.Should().Be("/discovered/java");
    }

    [Fact]
    public async Task IncompatibleExplicitJavaIsRefusedBeforeTheStarterWithoutFallback()
    {
        var locator = new RecordingJavaLocator(21, "/compatible/java");
        await using var eco = await Ecosystem.StartAsync(new Fake(), locator, javaTarget: null);
        var starter = new RecordingStarter();
        var request = new LaunchRequest(LaunchIdentity.Named("Test_Player"), "/wrong/java");
        var subject = new EntityRef(MinecraftPlugin.Kind, Fake.Version);

        var describe = () => eco.Launch.DescribeAsync(subject, request, CancellationToken.None);

        await describe.Should().ThrowAsync<JavaRuntimeNotFoundException>()
            .WithMessage("*major 21*requires 17*");
        locator.Discoveries.Should().Be(0);
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ManagedJavaLaunchesTheActiveGenerationTargetThroughThePlatform()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "managed", "Managed", Fake.Version,
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        var generation = ManagedJava(instance.StorageRoot);
        var pending = await eco.PrepareManagedJavaAsync(instance.Id, generation);
        await eco.ConfirmManagedJavaAsync(instance.Id, 1, pending.Generation);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        // The confined generation target, not a discovered or explicit absolute path, is what ReLib
        // hands the platform: the realm resolves it to a concrete path at the process boundary.
        starter.Request!.Executable.Should().Be(generation.ExecutableTarget);
    }

    [Fact]
    public async Task AutomaticJavaPrefersAnInstalledManagedGenerationOverDiscovery()
    {
        // The default resolution order puts a compatible managed runtime ahead of discovery: an
        // Automatic instance that already has one installed launches it without probing the machine.
        var locator = new RecordingJavaLocator(17, "/discovered/java");
        await using var eco = await Ecosystem.StartAsync(new Fake(), locator, javaTarget: null);
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "auto", "Auto", Fake.Version));
        var generation = ManagedJava(instance.StorageRoot);
        var pending = await eco.PrepareManagedJavaAsync(instance.Id, generation);
        await eco.ConfirmManagedJavaAsync(instance.Id, 1, pending.Generation);
        var starter = new RecordingStarter();

        var outcome = await eco.LaunchInstanceAsync(
            instance.Id, starter, new LaunchRequest(LaunchIdentity.Named("Test_Player")));

        outcome.Successful.Should().BeTrue();
        starter.Request!.Executable.Should().Be(generation.ExecutableTarget);
        locator.Discoveries.Should().Be(0, "an installed managed runtime is preferred to discovery");
    }

    [Fact]
    public async Task ManagedJavaWithNoInstalledGenerationIsRefusedBeforeTheStarter()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "managed", "Managed", Fake.Version,
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        // Pending only, never confirmed applied: a launch trusts only an active generation.
        await eco.PrepareManagedJavaAsync(instance.Id, ManagedJava(instance.StorageRoot));
        var starter = new RecordingStarter();
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);

        var describe = () => eco.Launch.DescribeAsync(
            subject, new LaunchRequest(LaunchIdentity.Named("Test_Player")), CancellationToken.None);

        await describe.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*managed Java*install*");
        starter.Calls.Should().Be(0);
    }

    [Fact]
    public async Task ManagedJavaWithTheWrongMajorIsRefusedBeforeTheStarter()
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var instance = await eco.CreateInstanceAsync(new CreateMinecraftInstance(
            "managed", "Managed", Fake.Version,
            Java: new MinecraftJavaPolicy(MinecraftJavaMode.Managed)));
        // The profile requires 17; an active generation for 21 is a stale pin from another version.
        var generation = ManagedJava(instance.StorageRoot, major: 21);
        var pending = await eco.PrepareManagedJavaAsync(instance.Id, generation);
        await eco.ConfirmManagedJavaAsync(instance.Id, 1, pending.Generation);
        var starter = new RecordingStarter();
        var subject = new EntityRef(MinecraftPlugin.Kind, instance.Id);

        var describe = () => eco.Launch.DescribeAsync(
            subject, new LaunchRequest(LaunchIdentity.Named("Test_Player")), CancellationToken.None);

        await describe.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*managed Java 21*requires Java 17*");
        starter.Calls.Should().Be(0);
    }

    private static Re.Eco.Minecraft.Java.ManagedJavaGeneration ManagedJava(
        string root, int major = 17)
    {
        var generation = "abc123def456abc123def456";
        var generationTarget = $"{root}/runtime/{generation}";
        var target = $"{root}/runtime-sources/{generation}/0000-runtime.tar.gz";
        return new Re.Eco.Minecraft.Java.ManagedJavaGeneration(
            "adoptium",
            $"temurin-{major}.0.10+7",
            major,
            generation,
            generationTarget,
            $"{generationTarget}/bin/java",
            0x1ED,
            Re.Eco.Minecraft.Java.ManagedJavaRecipeKind.TarGzip,
            1,
            [new SourceDeclaration("net", "https://java.example/", "managed Java runtime")],
            [
                new Re.Eco.Minecraft.Java.ManagedJavaArtifact(
                    "https://java.example/runtime.tar.gz",
                    "https://java.example/",
                    target,
                    "archives/runtime.tar.gz",
                    "sha256:" + new string('a', 64),
                    1234,
                    false,
                    null),
            ]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("seventeen_letters_")]
    [InlineData("not-valid")]
    [InlineData("Pl\u00e1yer")]
    public async Task MissingOrInvalidOfflineIdentityIsRefusedBeforeTheStarter(string? identity)
    {
        await using var eco = await Ecosystem.StartAsync(new Fake());
        var starter = new RecordingStarter();

        var launch = () => eco.LaunchAsync(starter, identity);

        await launch.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*identity*");
        starter.Calls.Should().Be(0);
    }

    /// <summary>The one store a fixture host binds every registry to. A test-only reach into the
    /// host is how this file simulates an instance settings edit racing a pending approval; the
    /// production path offers no other way to change a descriptor between preview and start.</summary>
    private static MinecraftInstanceRegistry RegistryOf(Ecosystem eco)
    {
        var store = (IStore)eco.Host.GetType()
            .GetField(
                "_store",
                System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance)!
            .GetValue(eco.Host)!;
        return new MinecraftInstanceRegistry(store);
    }

    private sealed class RecordingJavaLocator(int inspectedMajor, string? discovered = null)
        : IJavaRuntimeLocator
    {
        public List<string> Inspected { get; } = [];
        public int Discoveries { get; private set; }

        public Task<JavaRuntimeResult?> InspectAsync(
            string javaPath,
            CancellationToken ct = default)
        {
            Inspected.Add(javaPath);
            return Task.FromResult<JavaRuntimeResult?>(new JavaRuntimeResult
            {
                JavaPath = javaPath,
                Version = $"{inspectedMajor}.0.0",
                MajorVersion = inspectedMajor,
            });
        }

        public Task<JavaRuntimeResult?> FindAnyAsync(CancellationToken ct = default) =>
            FindAsync(new JavaRequirement(), ct);

        public Task<JavaRuntimeResult?> FindAsync(
            JavaRequirement requirement,
            CancellationToken ct = default)
        {
            Discoveries++;
            return Task.FromResult<JavaRuntimeResult?>(discovered is null
                ? null
                : new JavaRuntimeResult
                {
                    JavaPath = discovered,
                    Version = "17.0.0",
                    MajorVersion = 17,
                });
        }
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public int Calls { get; private set; }
        public ProcessSpec? Request { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Calls++;
            Request = spec;
            return Task.FromResult(new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: 0,
                StandardOutput: string.Empty,
                StandardError: string.Empty,
                Error: null,
                Duration: TimeSpan.Zero));
        }
    }
}
