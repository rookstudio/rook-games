using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Module.Testing;
using Re.Platform;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleJavaTests
{
    [Fact]
    public async Task InspectsThroughTheInjectedProbeAtTheRequiredMajor()
    {
        var probes = 0;
        var probe = new TestJavaRuntimeProbe
        {
            OnInspect = (executable, minimum) =>
            {
                probes++;
                minimum.Should().Be(HytaleJava.RequiredMajor);
                return new JavaRuntimeInfo(executable, true, true, 25, "Java 25");
            },
        };
        var java = new HytaleJava(probe);

        var info = await java.InspectAsync("  /opt/jdk-25/bin/java  ");

        probes.Should().Be(1);
        info.Executable.Should().Be("/opt/jdk-25/bin/java");
        info.Exists.Should().BeTrue();
        info.Major.Should().Be(25);
        info.Compatible.Should().BeTrue();
        info.Detail.Should().Be("Java 25");
    }

    [Fact]
    public async Task KeepsTheJava25CompatibilityRuleOverAnOlderProbeAnswer()
    {
        var probe = new TestJavaRuntimeProbe
        {
            OnInspect = (executable, _) =>
                new JavaRuntimeInfo(executable, true, true, 17, "Java 17"),
        };
        var java = new HytaleJava(probe);

        var info = await java.InspectAsync("/opt/jdk-17/bin/java");

        info.Major.Should().Be(17);
        info.Compatible.Should().BeFalse("Hytale requires Java 25 regardless of the probe minimum");
        info.Detail.Should().Be("Java 17");
    }

    [Fact]
    public async Task ReportsAMissingExecutableWithoutThrowing()
    {
        var probe = new TestJavaRuntimeProbe
        {
            OnInspect = (executable, _) =>
                new JavaRuntimeInfo(executable, false, false, null, "Java executable was not found."),
        };
        var java = new HytaleJava(probe);

        var info = await java.InspectAsync(Path.Combine(
            Path.GetTempPath(), Guid.NewGuid().ToString("n"), "java"));

        info.Exists.Should().BeFalse();
        info.Major.Should().BeNull();
        info.Compatible.Should().BeFalse();
        info.Detail.Should().Be("Java executable was not found.");
    }

    [Fact]
    public async Task DoesNotAskTheProbeWithoutAConfiguredExecutable()
    {
        var probe = new TestJavaRuntimeProbe
        {
            OnInspect = (_, _) => throw new InvalidOperationException("the probe must not run"),
        };
        var java = new HytaleJava(probe);

        var info = await java.InspectAsync("   ");

        info.Executable.Should().BeNull();
        info.Compatible.Should().BeFalse();
    }
}

public sealed class HytaleLaunchTests
{
    [Fact]
    public async Task BuildsTheDocumentedOfflineInvocation()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(root);
            var local = await launch.DescribeLocalAsync(
                new EntityRef(HytalePlugin.Kind, instance.Id),
                new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true),
                CancellationToken.None);

            local.Executable.Should().Be(HytaleLayout.ClientExecutable(instance.GameDirectory));
            local.Arguments.Should().ContainInOrder(
                "--app-dir", instance.GameDirectory,
                "--user-dir", instance.UserDataDirectory,
                "--java-exec", instance.JavaExecutable!,
                "--name", profile.Name,
                "--auth-mode", "offline",
                "--uuid", profile.Uuid);
            local.WorkingArea.Should().Be(instance.GameDirectory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DescribesOfflineWithoutTokenArgumentsOrSecrets()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(root);
            var description = await launch.DescribeAsync(
                new EntityRef(HytalePlugin.Kind, instance.Id),
                new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true),
                CancellationToken.None);

            description.Arguments.Should().ContainInOrder("--auth-mode", "offline");
            description.Arguments.Should().NotContain("--identity-token");
            description.Arguments.Should().NotContain("--session-token");
            description.Arguments.Should().NotContain(HytaleLaunch.IdentityTokenPlaceholder);
            description.Arguments.Should().NotContain(HytaleLaunch.SessionTokenPlaceholder);
            description.Secrets.Should().BeEmpty("offline play passes no game-session material");
            description.Environment.Keys.Should().NotContain(
                key => key.Contains("TOKEN", StringComparison.OrdinalIgnoreCase));
            description.Caveat.Should().Be(HytaleLaunch.OfflineCaveat);
            description.Caveat.Should().Contain("require an offline token");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ReportsAFakeOfflineTokenRefusalAsAFailedLaunch()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(root);
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true);
            var description = await launch.DescribeAsync(
                subject, request, CancellationToken.None);
            var starter = new RefusingOfflineTokenStarter();

            var outcome = await launch.StartAsync(
                subject, request, description, starter, CancellationToken.None);

            starter.Spec.Should().NotBeNull();
            starter.Spec!.Secrets.Should().BeEmpty(
                "an offline start must not carry token references");
            starter.Spec!.Arguments.Should().NotContain(HytaleLaunch.IdentityTokenPlaceholder);
            starter.Spec!.Arguments.Should().NotContain(HytaleLaunch.SessionTokenPlaceholder);
            outcome.Started.Should().BeTrue();
            outcome.Successful.Should().BeFalse(
                "a client that exits for a missing offline token is a refusal, not a success");
            outcome.ExitCode.Should().Be(3);
            outcome.StandardError.Should().Contain("offline token");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StartsTheApprovedProcessThroughTheStarter()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(root);
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true);
            var description = await launch.DescribeAsync(
                subject, request, CancellationToken.None);
            if (OperatingSystem.IsLinux())
            {
                description.Environment["LD_LIBRARY_PATH"].Should().StartWith(
                    Path.Combine(instance.GameDirectory, "Client"));
            }

            var approved = description with
            {
                Environment = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["LD_LIBRARY_PATH"] = "/approved/libraries",
                },
            };
            var starter = new RecordingStarter();
            var outcome = await launch.StartAsync(
                subject, request, approved, starter, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            starter.Spec.Should().NotBeNull();
            starter.Spec!.Executable.Should().Be(approved.Executable);
            starter.Spec.Arguments.Should().Equal(approved.Arguments);
            starter.Spec.WaitForExit.Should().BeTrue();
            starter.Spec.Ownership.Should().Be(ProcessOwnership.Platform);
            if (OperatingSystem.IsLinux())
            {
                starter.Spec.Environment["LD_LIBRARY_PATH"].Should().Be(
                    "/approved/libraries",
                    "StartAsync must use the approved description instead of rebuilding it");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesOnlineWithoutAccountsAndASecondLaunch()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, launch, instance, profile) = await PrepareAsync(root);
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var online = () => launch.DescribeAsync(
                subject,
                new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: false),
                CancellationToken.None);
            await online.Should().ThrowAsync<HytaleException>()
                .WithMessage("*account*");

            var runningGame = new HytaleGame(
                game.State,
                game.Discovery,
                TestTree.Probe(),
                () => true);
            var running = new HytaleLaunch(runningGame, () => true);
            var second = () => running.DescribeAsync(
                subject,
                new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true),
                CancellationToken.None);
            await second.Should().ThrowAsync<HytaleException>()
                .WithMessage("*already running*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddsOnlyTheRequestedExtraArguments()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(root);
            var local = await launch.DescribeLocalAsync(
                new EntityRef(HytalePlugin.Kind, instance.Id),
                new LaunchRequest(
                    LaunchIdentity.Named(profile.Id),
                    Offline: true,
                    Arguments: ["-windowed", "hello world"]),
                CancellationToken.None);
            local.Arguments.TakeLast(2).Should().Equal("-windowed", "hello world");
            var plain = await launch.DescribeLocalAsync(
                new EntityRef(HytalePlugin.Kind, instance.Id),
                new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true),
                CancellationToken.None);
            plain.Arguments.Should().NotContain("-windowed",
                "request-carried arguments never mutate later launches");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAnOlderJavaBeforeStartingTheClient()
    {
        if (OperatingSystem.IsWindows())
            return;
        var root = TestTree.NewRoot();
        try
        {
            var (_, launch, instance, profile) = await PrepareAsync(
                root,
                new TestJavaRuntimeProbe
                {
                    OnInspect = (executable, _) => new JavaRuntimeInfo(
                        executable,
                        File.Exists(executable),
                        false,
                        17,
                        "Java 17"),
                });
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id), Offline: true);
            var description = await launch.DescribeAsync(
                subject, request, CancellationToken.None);
            var start = () => launch.StartAsync(
                subject, request, description, new RecordingStarter(),
                CancellationToken.None);
            await start.Should().ThrowAsync<HytaleException>()
                .WithMessage("*Java 25*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(HytaleGame Game, HytaleLaunch Launch, HytaleInstance Instance,
        HytaleProfile Profile)> PrepareAsync(
        string root,
        TestJavaRuntimeProbe? probe = null)
    {
        var gameDirectory = Path.Combine(root, "game");
        TestTree.Client(gameDirectory);
        var javaHome = Path.Combine(root, "jre");
        TestTree.Java(javaHome);
        var state = new HytaleState(new InMemoryStore(), Path.Combine(root, "data"));
        var instance = await state.AddInstanceAsync(
            new HytaleInstance(
                "play",
                "Play",
                "custom",
                gameDirectory,
                state.OwnedUserData("play"),
                true,
                HytaleLayout.JavaIn(javaHome),
                "release",
                "72",
                null,
                "test"),
            select: true);
        var profile = await state.AddProfileAsync("Player", null, select: true);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            probe ?? TestTree.Probe(),
            () => false);
        return (game, new HytaleLaunch(game, () => false), instance, profile);
    }

    private sealed class RecordingStarter : IProcessStarter
    {
        public ProcessSpec? Spec { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Spec = spec;
            return Task.FromResult(new ProcessOutcome(
                true, true, 0, string.Empty, string.Empty, null, TimeSpan.Zero));
        }
    }

    private sealed class RefusingOfflineTokenStarter : IProcessStarter
    {
        public ProcessSpec? Spec { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Spec = spec;
            return Task.FromResult(new ProcessOutcome(
                Started: true,
                Successful: false,
                ExitCode: 3,
                StandardOutput: string.Empty,
                StandardError: "Hytale client refused: an offline token is required.",
                Error: "process exited with code 3",
                Duration: TimeSpan.FromSeconds(1)));
        }
    }
}

public sealed class HytaleArgumentTests
{
    [Fact]
    public void SplitsQuotedArgumentsWithoutAShell()
    {
        HytaleArguments.Split("-windowed -lang \"en US\" 'single value'")
            .Should().Equal("-windowed", "-lang", "en US", "single value");
        var unterminated = () => HytaleArguments.Split("-lang \"en");
        unterminated.Should().Throw<HytaleException>().WithMessage("*unterminated*");
    }
}
