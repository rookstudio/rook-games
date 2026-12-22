using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.RimWorld.Tests;

/// <summary>The kernel-facing shapes RimWorld produces: the declared storage roots, the exact
/// ModsConfig plan, and the process invocation a native launch requests.</summary>
public sealed class RimWorldKernelTests : IDisposable
{
    private readonly TestTree _tree = new();

    public void Dispose() => _tree.Dispose();

    [Fact]
    public void StorageDeclaresTheGameConfigAndLauncherRootsAndSealsUserSaves()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        var workspace = Workspace(game, config);
        var install = workspace.ResolveInstall();

        var declaration = new RimWorldStorage(workspace).Describe();

        declaration.WritableRoots.Select(root => root.Target).Should().Equal(
            Path.GetFullPath(game),
            Path.Combine(Path.GetFullPath(config), "Config"),
            Path.GetFullPath(workspace.DataRoot));
        declaration.WritableRoots.Should().OnlyContain(root => root.Kind == "fs");
        declaration.WritableRoots.Single(root => root.Target == Path.GetFullPath(game))
            .Custody.Should().Be(Custody.Borrowed);
        declaration.WritableRoots.Where(root => root.Target != Path.GetFullPath(game))
            .Should().OnlyContain(root => root.Custody == Custody.Owned);
        declaration.SealedSubtrees.Should().ContainSingle()
            .Which.Prefix.Should().Be(Path.Combine(Path.GetFullPath(config), "Saves"));
        declaration.SealedSubtrees.Single().Reason.Should().Be("rimworld-user-saves");
        RimWorldStorage.ConfigRoot(install)
            .Should().Be(Path.Combine(Path.GetFullPath(config), "Config"));
    }

    [Fact]
    public async Task ProfileApplyPlanNamesExactRootsAndRelativeTargets()
    {
        var game = _tree.CreateGame();
        _tree.CreateMod(game, "Alpha", "author.alpha");
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["ludeon.rimworld", "author.alpha"]);
        var workspace = Workspace(game, config);
        var journal = new TestJournal();
        workspace.Bind(journal);
        workspace.SaveProfile("main", overwrite: false);

        var steps = await new RimWorldPlan(workspace)
            .PlanAsync(new EntityRef(RimWorldSubject.Kind, "main"), default);

        var configRoot = RimWorldStorage.ConfigRoot(workspace.ResolveInstall());
        var dataRoot = Path.GetFullPath(workspace.DataRoot);
        steps.Should().HaveCount(2);
        steps.Select(step => step.Step.Root).Distinct(StringComparer.Ordinal)
            .Should().BeEquivalentTo(configRoot, dataRoot);
        steps.Select(step => step.Step.Id.Value)
            .Should().Contain("ModsConfig.xml")
            .And.Contain(target => target.StartsWith("backups/ModsConfig-", StringComparison.Ordinal));
        steps.Should().OnlyContain(step => step.Step.Effects.All(effect =>
            effect.Kind == EffectKinds.FileSystem && effect.Write));
        steps.Single(step => step.Step.Id.Value == "ModsConfig.xml")
            .Expected.Should().ContainKey("ModsConfig.xml");

        journal.Apply(steps);

        File.Exists(Path.Combine(configRoot, "ModsConfig.xml")).Should().BeTrue();
        Directory.GetFiles(workspace.SettingsStore.Backups).Should().ContainSingle();
    }

    [Fact]
    public void ProfileDeletePlansADeleteEffectUnderTheDataRoot()
    {
        var game = _tree.CreateGame();
        var config = _tree.Combine("config");
        _tree.WriteModsConfig(config, ["ludeon.rimworld"]);
        var workspace = Workspace(game, config);
        var journal = new TestJournal();
        workspace.Bind(journal);
        workspace.SaveProfile("victim", overwrite: false);

        workspace.DeleteProfile("victim");

        var delete = journal.Applications.Last().Should().ContainSingle().Subject;
        delete.Step.Root.Should().Be(Path.GetFullPath(workspace.DataRoot));
        delete.Step.Id.Value.Should().Be("profiles/victim.json");
        delete.Step.Effects.Should().ContainSingle()
            .Which.Kind.Should().Be(EffectKinds.FileDelete);
        File.Exists(Path.Combine(workspace.SettingsStore.Profiles, "victim.json")).Should().BeFalse();
    }

    [Fact]
    public async Task TheLaunchSubjectPlansNothingToReconcile()
    {
        var game = _tree.CreateGame();
        var workspace = Workspace(game, _tree.Combine("config"));

        var steps = await new RimWorldPlan(workspace).PlanAsync(
            new EntityRef(RimWorldSubject.Kind, RimWorldSubject.InstallId), default);

        steps.Should().BeEmpty();
    }

    [Fact]
    public async Task LaunchBuildsTheDetachedProcessSpecFromTheApprovedDescription()
    {
        var game = _tree.CreateGame();
        var workspace = Workspace(game, _tree.Combine("config"));
        var launch = new RimWorldLaunch(workspace);
        var subject = new EntityRef(RimWorldSubject.Kind, "local");
        var request = new LaunchRequest(Identity: null, Arguments: ["--quicktest"]);

        var description = await launch.DescribeAsync(subject, request, default);

        description.Executable.Should().Be(Path.Combine(game, "RimWorldLinux"));
        description.Arguments.Should().Equal("--quicktest");
        description.WorkingArea.Should().Be(Path.GetFullPath(game));
        description.Areas.Should().BeEmpty();
        description.Environment.Should().BeEmpty();
        description.Ownership.Should().Be(ProcessOwnership.Detached);

        var approved = description with
        {
            Environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["STEAM_APP_ID"] = "294100",
            },
        };
        var starter = new CapturingStarter();
        var outcome = await launch.StartAsync(subject, request, approved, starter, default);

        outcome.Started.Should().BeTrue();
        starter.Spec.Should().NotBeNull();
        var spec = starter.Spec!;
        spec.Executable.Should().Be(Path.Combine(game, "RimWorldLinux"));
        spec.Arguments.Should().Equal("--quicktest");
        spec.WorkingArea.Should().Be(Path.GetFullPath(game));
        spec.Areas.Should().BeEmpty();
        spec.Environment.Should().ContainSingle()
            .Which.Should().Be(new KeyValuePair<string, string>("STEAM_APP_ID", "294100"));
        spec.Ownership.Should().Be(ProcessOwnership.Detached);
        spec.WaitForExit.Should().BeFalse();
    }

    [Fact]
    public async Task AnApprovedLaunchRefusesArgumentsThatDifferFromTheRequest()
    {
        var game = _tree.CreateGame();
        var workspace = Workspace(game, _tree.Combine("config"));
        var launch = new RimWorldLaunch(workspace);
        var subject = new EntityRef(RimWorldSubject.Kind, RimWorldSubject.InstallId);
        var approved = await launch.DescribeAsync(
            subject, new LaunchRequest(Arguments: ["--quicktest"]), default);
        var starter = new CapturingStarter();

        var outcome = await launch.StartAsync(
            subject,
            new LaunchRequest(Arguments: ["--different"]),
            approved,
            starter,
            default);

        outcome.Started.Should().BeFalse();
        outcome.Error.Should().Contain("does not match");
        starter.Spec.Should().BeNull();
    }

    [Fact]
    public async Task AnApprovedLaunchRefusesWhileTheGameRuns()
    {
        var game = _tree.CreateGame();
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: _tree.Combine("config"),
            isGameRunning: () => true,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));
        workspace.Bind(new TestJournal());
        var launch = new RimWorldLaunch(workspace);
        var subject = new EntityRef(RimWorldSubject.Kind, RimWorldSubject.InstallId);
        var description = await launch.DescribeAsync(subject, new LaunchRequest(null), default);

        var outcome = await launch.StartAsync(
            subject, new LaunchRequest(null), description, new CapturingStarter(), default);

        outcome.Started.Should().BeFalse();
        outcome.Error.Should().Contain("already running");
    }

    [Fact]
    public async Task LaunchRefusesWhenNoNativeExecutableExists()
    {
        var game = _tree.CreateGame("Empty");
        File.Delete(Path.Combine(game, "RimWorldLinux"));
        var workspace = Workspace(game, _tree.Combine("config"));

        var describe = () => new RimWorldLaunch(workspace).DescribeAsync(
            new EntityRef(RimWorldSubject.Kind, "local"),
            new LaunchRequest(Identity: null),
            default);

        await describe.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*No RimWorld executable was found*");
    }

    [Fact]
    public void FindsThe17LinuxEntrypointBeforeOlderNames()
    {
        var game = _tree.CreateGame();
        File.WriteAllText(Path.Combine(game, "RimWorld"), string.Empty);

        var executable = RimWorldLaunch.FindExecutable(game, RuntimePlatform.Linux);

        executable.Should().NotBeNull();
        executable!.Program.Should().Be(Path.Combine(game, "RimWorld"));
        executable.Arguments.Should().BeEmpty();
    }

    [Fact]
    public void FindsTheWindowsExeBeforeOlderNames()
    {
        var game = _tree.Combine("windows");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "RimWorldWin64.exe"), string.Empty);
        File.WriteAllText(Path.Combine(game, "RimWorld.exe"), string.Empty);

        var executable = RimWorldLaunch.FindExecutable(game, RuntimePlatform.Windows);

        executable.Should().NotBeNull();
        executable!.Program.Should().Be(Path.Combine(game, "RimWorld.exe"));
    }

    [Fact]
    public void FindsTheMacBundleBinaryFromTheBundleAndTheDiscoveryResult()
    {
        var bundle = _tree.Combine("mac/RimWorld.app");
        var resources = Path.Combine(bundle, "Contents", "Resources");
        Directory.CreateDirectory(Path.Combine(resources, "Data", "Core"));
        Directory.CreateDirectory(Path.Combine(bundle, "Contents", "MacOS"));
        var binary = Path.Combine(bundle, "Contents", "MacOS", "RimWorld");
        File.WriteAllText(binary, string.Empty);

        var fromBundle = RimWorldLaunch.FindExecutable(bundle, RuntimePlatform.MacOS);
        fromBundle.Should().NotBeNull();
        fromBundle!.Program.Should().Be(binary);

        var install = new RimWorldInstall(
            _tree.Combine("elsewhere"),
            _tree.Combine("config"),
            "1.7.0 rev1",
            "1.7",
            "known-path",
            null,
            FromSteam: false,
            SteamInstallDir: null)
        {
            ContentDir = resources,
            BundleDir = bundle,
        };

        var fromInstall = RimWorldLaunch.FindExecutable(install, RuntimePlatform.MacOS);
        fromInstall.Should().NotBeNull();
        fromInstall!.Program.Should().Be(binary);
    }

    private RimWorldWorkspace Workspace(string? game, string? config)
    {
        var workspace = new RimWorldWorkspace(
            _tree.Combine("data"),
            environmentGameDir: game,
            environmentConfigDir: config,
            isGameRunning: () => false,
            platform: RimWorldPlatform.Linux,
            home: _tree.Combine("home"));
        workspace.Bind(new TestJournal());
        return workspace;
    }

    private sealed class CapturingStarter : IProcessStarter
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
                TimeSpan.Zero));
        }
    }
}
