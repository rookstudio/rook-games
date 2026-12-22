using FluentAssertions;
using Re.Module.Testing;
using Re.Platform;

namespace Re.Eco.HoYo.Tests;

public sealed class HoYoPlatformTests
{
    [Fact]
    public void SystemPlatformReadsFoldersFromTheInjectedEnvironment()
    {
        using var tree = new TempTree();
        var programFiles = Path.Combine(tree.Root, "program-files");
        var programFilesX86 = Path.Combine(tree.Root, "program-files-x86");
        var localAppData = Path.Combine(tree.Root, "local-app-data");
        var profile = Path.Combine(tree.Root, "profile");
        var environment = new TestPlatformEnvironment()
            .SetFolder(Environment.SpecialFolder.ProgramFiles, programFiles)
            .SetFolder(Environment.SpecialFolder.ProgramFilesX86, programFilesX86)
            .SetFolder(Environment.SpecialFolder.LocalApplicationData, localAppData)
            .SetFolder(Environment.SpecialFolder.UserProfile, profile);
        var platform = new HoYoSystemPlatform(environment);

        platform.ProgramFiles.Should().Be(programFiles);
        platform.ProgramFilesX86.Should().Be(programFilesX86);
        platform.LocalAppData.Should().Be(localAppData);
        platform.UserProfile.Should().Be(profile);
        platform.IsWindows.Should().Be(environment.IsWindows);
    }

    [Fact]
    public void SystemPlatformFailsClosedForUnsafeSpecialFolders()
    {
        using var tree = new TempTree();
        var environment = new TestPlatformEnvironment()
            .SetFolder(Environment.SpecialFolder.ProgramFiles, "relative/program-files")
            .SetFolder(
                Environment.SpecialFolder.ProgramFilesX86,
                Path.Combine(tree.Root, "..", "escape"))
            .SetFolder(Environment.SpecialFolder.LocalApplicationData, string.Empty)
            .SetFolder(Environment.SpecialFolder.UserProfile, tree.Root + "\0");
        var platform = new HoYoSystemPlatform(environment);

        platform.ProgramFiles.Should().BeNull();
        platform.ProgramFilesX86.Should().BeNull();
        platform.LocalAppData.Should().BeNull();
        platform.UserProfile.Should().BeNull();
    }

    [Fact]
    public void SystemPlatformHandsOffShellStartsThroughTheExternalHandoffSeam()
    {
        var environment = new TestPlatformEnvironment { IsWindows = true };
        var sessions = new RecordingProcessSessions();
        var handoff = new RecordingHandoff(new ExternalHandoffResult(true));
        var platform = new HoYoSystemPlatform(environment, sessions, handoff);

        var result = platform.Start(new HoYoProcessRequest(
            "steam://rungameid/1671200",
            ShellExecute: true,
            HandoffName: HoYoExternalLaunchables.SteamUri));

        result.Started.Should().BeTrue();
        result.Error.Should().BeNull();
        var request = handoff.Requests.Should().ContainSingle().Subject;
        request.Target.Should().Be("steam://rungameid/1671200");
        request.Scheme.Should().Be("steam");
        request.Name.Should().Be(HoYoExternalLaunchables.SteamUri);
        request.Arguments.Should().BeNull();
        sessions.Specs.Should().BeEmpty("a shell handoff never starts a process directly");
    }

    [Fact]
    public void SystemPlatformMapsHandoffRefusalsToTheProcessStartOutcome()
    {
        var environment = new TestPlatformEnvironment { IsWindows = true };
        var handoff = new RecordingHandoff(
            new ExternalHandoffResult(false, "host.grant-denied", "Host refused the handoff."));
        var platform = new HoYoSystemPlatform(environment, null, handoff);

        var result = platform.Start(new HoYoProcessRequest(
            "steam://rungameid/1671200",
            ShellExecute: true,
            HandoffName: HoYoExternalLaunchables.SteamUri));

        result.Started.Should().BeFalse();
        result.Error.Should().Be("Host refused the handoff.");

        handoff.Result = new ExternalHandoffResult(false, "host.grant-denied", null);
        platform.Start(new HoYoProcessRequest(
            "steam://rungameid/1671200",
            ShellExecute: true,
            HandoffName: HoYoExternalLaunchables.SteamUri))
            .Error.Should().Be("host.grant-denied");
    }

    [Fact]
    public void SystemPlatformStartsNonShellExecutablesThroughProcessSessions()
    {
        var environment = new TestPlatformEnvironment { IsWindows = true };
        var sessions = new RecordingProcessSessions();
        var handoff = new RecordingHandoff(new ExternalHandoffResult(true));
        var platform = new HoYoSystemPlatform(environment, sessions, handoff);

        var result = platform.Start(new HoYoProcessRequest(
            "/opt/HoYoPlay/HYP.exe",
            Arguments: "--flag \"two words\"",
            WorkingDirectory: "/opt/HoYoPlay"));

        result.Started.Should().BeTrue();
        var spec = sessions.Specs.Should().ContainSingle().Subject;
        spec.Executable.Should().Be("/opt/HoYoPlay/HYP.exe");
        spec.Arguments.Should().Equal("--flag", "two words");
        spec.WorkingDirectory.Should().Be("/opt/HoYoPlay");
        handoff.Requests.Should().BeEmpty("an executable start is not an external handoff");
    }

    [Fact]
    public void SystemPlatformDoesNotFallBackToDirectProcessStartsWhenAHostSeamIsPresent()
    {
        var environment = new TestPlatformEnvironment { IsWindows = true };
        var sessions = new RecordingProcessSessions();
        var shellOnly = new HoYoSystemPlatform(environment, sessions, externalHandoff: null);

        var shellResult = shellOnly.Start(new HoYoProcessRequest(
            "steam://rungameid/1671200",
            ShellExecute: true,
            HandoffName: HoYoExternalLaunchables.SteamUri));

        shellResult.Started.Should().BeFalse();
        shellResult.Error.Should().Contain("external handoff");
        sessions.Specs.Should().BeEmpty();

        var handoff = new RecordingHandoff(new ExternalHandoffResult(true));
        var handoffOnly = new HoYoSystemPlatform(environment, processSessions: null, handoff);
        var processResult = handoffOnly.Start(new HoYoProcessRequest(
            "/opt/HoYoPlay/HYP.exe",
            WorkingDirectory: "/opt/HoYoPlay"));

        processResult.Started.Should().BeFalse();
        processResult.Error.Should().Contain("process session");
        handoff.Requests.Should().BeEmpty();
    }

    private sealed class RecordingHandoff(ExternalHandoffResult result) : IExternalHandoff
    {
        public List<ExternalHandoffRequest> Requests { get; } = [];

        public ExternalHandoffResult Result { get; set; } = result;

        public Task<ExternalHandoffResult> HandoffAsync(
            ExternalHandoffRequest request,
            CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingProcessSessions : IProcessSessions
    {
        public List<ProcessSessionSpec> Specs { get; } = [];

        public Task<IProcessSession> StartAsync(
            ProcessSessionSpec spec,
            CancellationToken ct = default)
        {
            Specs.Add(spec);
            return Task.FromResult<IProcessSession>(new FakeSession());
        }

        public IReadOnlyList<IProcessSession> List() => [];

        public IProcessSession? Find(string id) => null;
    }

    private sealed class FakeSession : IProcessSession
    {
        public string Id => "session-1";

        public int? ProcessId => 42;

        public bool HasExited => false;

        public int? ExitCode => null;

        public string? OutputPath => null;

        public Task<ProcessSessionResult> WaitAsync(CancellationToken ct = default) =>
            Task.FromResult(new ProcessSessionResult(true, true, 0, null, TimeSpan.Zero));

        public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task<string> ReadOutputAsync(int maxChars = 64 * 1024, CancellationToken ct = default) =>
            Task.FromResult(string.Empty);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
