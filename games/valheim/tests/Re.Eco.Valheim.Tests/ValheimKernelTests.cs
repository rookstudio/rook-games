using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Module.Valheim;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Eco.Valheim.Tests;

public sealed class ValheimKernelTests : IDisposable
{
    private readonly TempTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public async Task StorageBoundaryDeclaresTheLauncherGameAndUserRootsWithSealedWorlds()
    {
        var (layout, _, _) = Setup();
        var provider = new ValheimStorageBoundaryProvider(layout);

        var declaration = await provider.DescribeAsync(
            new EntityRef(ValheimPlugin.Kind, ValheimProfileNames.DefaultName), default);

        declaration.WritableRoots.Select(root => root.Target).Should().BeEquivalentTo(
        [
            Path.GetFullPath(layout.LauncherRoot),
            Path.GetFullPath(layout.GameDirectory!),
            Path.GetFullPath(layout.GameDataRoot),
        ]);
        declaration.SealedSubtrees.Select(seal => seal.Prefix).Should().BeEquivalentTo(
        [
            $"{Path.GetFullPath(layout.GameDataRoot)}/worlds",
            $"{Path.GetFullPath(layout.GameDataRoot)}/worlds_local",
            $"{Path.GetFullPath(layout.GameDataRoot)}/characters",
            $"{Path.GetFullPath(layout.GameDataRoot)}/characters_local",
        ]);
    }

    [Fact]
    public void PlanUsesTheDeclaredRootRelativeTargetsAndADeleteEffect()
    {
        var (layout, _, _) = Setup();
        var change = new ValheimProfileChange(
            ValheimProfileNames.DefaultName,
            [new ValheimFileWrite(
                "profiles/default/BepInEx/plugins/Author-Thing/Thing.dll",
                "dll"u8.ToArray())],
            ["profiles/default/BepInEx/plugins/Author-Thing/Old.dll"]);

        var steps = ValheimSteps.Build(layout, change);

        steps.Should().HaveCount(2);
        var write = steps[0];
        write.Step.Root.Should().Be(Path.GetFullPath(layout.LauncherRoot));
        write.Step.Effects.Should().ContainSingle().Which.Should().Be(
            new Effect(EffectKinds.FileSystem, "profiles/default/BepInEx/plugins/Author-Thing/Thing.dll", Write: true));
        write.Expected["profiles/default/BepInEx/plugins/Author-Thing/Thing.dll"]
            .Should().StartWith("sha256:");
        var delete = steps[1];
        delete.Step.Root.Should().Be(Path.GetFullPath(layout.LauncherRoot));
        delete.Step.Effects.Should().ContainSingle().Which.Kind.Should()
            .Be(EffectKinds.FileDelete);
        delete.Step.Reversibility.Should().Be(Reversibility.Irreversible);
    }

    [Fact]
    public async Task ApplyOverwritesWritesAndDeletesThroughTheKernel()
    {
        var (layout, _, _) = Setup();
        var profile = layout.ProfileRoot(ValheimProfileNames.DefaultName);
        var plugin = Path.Combine(profile, "BepInEx", "plugins", "Author-Thing");
        Directory.CreateDirectory(plugin);
        var existing = Path.Combine(plugin, "Thing.dll");
        File.WriteAllText(existing, "old bytes");
        var obsolete = Path.Combine(plugin, "Old.dll");
        File.WriteAllText(obsolete, "obsolete");
        var writer = TestWrites.Writer(layout);

        await writer.ApplyAsync(
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite(
                    "profiles/default/BepInEx/plugins/Author-Thing/Thing.dll",
                    "new bytes"u8.ToArray())],
                ["profiles/default/BepInEx/plugins/Author-Thing/Old.dll"]),
            default);

        File.ReadAllText(existing).Should().Be("new bytes");
        File.Exists(obsolete).Should().BeFalse();
    }

    [Fact]
    public void PlanRefusesATargetOutsideTheProfileOrTheLauncherRoot()
    {
        var (layout, _, _) = Setup();

        var outside = () => ValheimSteps.Build(
            layout,
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite("profiles/other/profile.json", [])],
                []));
        outside.Should().Throw<InvalidOperationException>().WithMessage("*outside profile*");

        var escape = () => ValheimSteps.Build(
            layout,
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite("profiles/default/../../escape.dll", [])],
                []));
        escape.Should().Throw<InvalidOperationException>();

        var absolute = () => ValheimSteps.Build(
            layout,
            new ValheimProfileChange(
                ValheimProfileNames.DefaultName,
                [new ValheimFileWrite("/etc/passwd", [])],
                []));
        absolute.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task LaunchDescribesAndStartsTheSameScriptInvocation()
    {
        var (layout, game, _) = Setup(withLoader: true);
        var launch = new ValheimLaunch(game);
        launch.SetArguments(["-console"]);

        var description = await launch.DescribeAsync(
            new EntityRef(ValheimPlugin.Kind, ValheimProfileNames.DefaultName),
            new LaunchRequest(null),
            default);

        description.Executable.Should().EndWith(ValheimSteam.StartScript);
        description.Arguments[0].Should().Be(layout.GameDirectory);
        description.Arguments.Should().Contain("-console");
        description.WorkingArea.Should().Be(layout.GameDirectory);
        description.Ownership.Should().Be(ProcessOwnership.Platform);
        description.Caveat.Should().BeNull();
        description.Environment["SteamAppId"].Should().Be("892970");
        description.Environment["SteamGameId"].Should().Be("892970");

        var approved = description with
        {
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["SteamAppId"] = "892970",
                ["SteamGameId"] = "892970",
                ["VALHEIM_TEST"] = "approved",
            },
        };
        var starter = new RecordingStarter();
        var outcome = await launch.StartAsync(
            new EntityRef(ValheimPlugin.Kind, ValheimProfileNames.DefaultName),
            new LaunchRequest(null),
            approved,
            starter,
            default);

        outcome.Started.Should().BeTrue();
        starter.Spec.Should().NotBeNull();
        starter.Spec!.Executable.Should().Be(description.Executable);
        starter.Spec.Arguments.Should().Equal(description.Arguments);
        starter.Spec.WorkingArea.Should().Be(layout.GameDirectory);
        starter.Spec.Environment.Should().BeEquivalentTo(approved.Environment);
        starter.Spec.WaitForExit.Should().BeTrue();
        starter.Spec.Ownership.Should().Be(ProcessOwnership.Platform);
    }

    [Fact]
    public async Task GameStatusReportsTheSteamInstallAndItsCapabilities()
    {
        var (_, game, _) = Setup(withLoader: true);

        var status = await new ValheimGameStatus(game).InspectAsync();

        status.Id.Should().Be("eco:valheim");
        status.DisplayName.Should().Be("Valheim");
        status.InstallState.Should().Be(LauncherGameInstallState.Installed);
        status.Capabilities.HasMods.Should().BeTrue();
        status.Capabilities.ManagesInstall.Should().BeFalse();
        status.Capabilities.ManagesLaunch.Should().BeTrue();
        status.Capabilities.ContributesInstances.Should().BeFalse();
        status.Capabilities.UsesAccounts.Should().BeFalse();
        status.Steps.Should().Contain(step => step.Label == "Valheim installed" && step.Done);
        status.SelectedSubject.Should().NotBeNull();
        status.SelectedSubject!.Kind.Should().Be(ValheimPlugin.Kind);
        status.SelectedSubject.Id.Should().Be(ValheimProfileNames.DefaultName);
        status.SelectedSubject.DisplayName.Should().Be(ValheimProfileNames.DefaultName);
    }

    [Fact]
    public async Task LaunchRefusesWhenTheGameIsMissingOrAlreadyRunning()
    {
        var layout = ValheimLayout.Create(_tree.PathOf("data"), null);
        var loader = new BepInExLoader(layout);
        var profiles = new ValheimProfiles(layout, loader, TestWrites.Writer(layout));
        var game = new ValheimGame(layout, null, null, loader, profiles);

        var missing = () => new ValheimLaunch(game).DescribeAsync(
            new EntityRef(ValheimPlugin.Kind, ValheimProfileNames.DefaultName),
            new LaunchRequest(null),
            default);
        await missing.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not installed*");

        var (_, runningGame, _) = Setup(withLoader: false, running: () => true);
        var running = () => new ValheimLaunch(runningGame, () => true).DescribeAsync(
            new EntityRef(ValheimPlugin.Kind, ValheimProfileNames.DefaultName),
            new LaunchRequest(null),
            default);
        await running.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already running*");
    }

    private (ValheimLayout Layout, ValheimGame Game, BepInExLoader Loader) Setup(
        bool withLoader = false,
        Func<bool>? running = null)
    {
        var install = _tree.PathOf("steam", "steamapps", "common", "Valheim");
        var environment = FakeSteam.Create(
            _tree.PathOf("steam"), install, ValheimSteam.LinuxExecutable);
        var layout = ValheimLayout.Create(
            _tree.PathOf("data"),
            install,
            home: _tree.PathOf("home"),
            xdgConfigHome: _tree.PathOf("config"));
        var loader = new BepInExLoader(layout, running);
        if (withLoader)
        {
            loader.InstallAsync(TestZips.LoaderPack(), "5.4.2360", false, default)
                .GetAwaiter().GetResult();
        }
        var profiles = new ValheimProfiles(
            layout, loader, TestWrites.Writer(layout), isGameRunning: running);
        profiles.EnsureDefaultActive();
        var game = new ValheimGame(layout, environment, null, loader, profiles, running);
        return (layout, game, loader);
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public ProcessSpec? Spec { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Spec = spec;
            return Task.FromResult(new ProcessOutcome(
                Started: true,
                Successful: true,
                ExitCode: 0,
                StandardOutput: null,
                StandardError: null,
                Error: null,
                Duration: TimeSpan.Zero));
        }
    }
}
