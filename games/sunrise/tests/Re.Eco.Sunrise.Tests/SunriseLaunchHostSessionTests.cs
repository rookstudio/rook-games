using FluentAssertions;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Sunrise.Tests;

/// <summary>When the host owns the read-once session file, the launch reserves its path in the
/// preview, materializes it only at start, and never writes a local session document.</summary>
public sealed class SunriseLaunchHostSessionTests
{
    [Fact]
    public async Task StartMaterializesTheHostLeaseAtTheReservedPathAndDisposesIt()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-host-session-{Guid.NewGuid():n}");
        var home = Path.Combine(root, "home");
        var sessionDirectory = Path.Combine(root, "sessions");
        var leasePath = Path.Combine(sessionDirectory, "session.json");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            var sessions = new HostLeaseSessions(leasePath);
            var launch = new SunriseLaunch(launcher, new FakeGames(), sessions);
            var subject = new EntityRef(SunrisePlugin.Kind, "demo");
            var request = new LaunchRequest(Identity: null);

            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);

            description.Environment["SUNRISE_SESSION_FILE"].Should().Be(leasePath);
            sessions.ReservedCount.Should().Be(1);
            sessions.MaterializedPaths.Should().BeEmpty("describe only reserves the path");
            File.Exists(leasePath).Should().BeFalse();

            var starter = new HostSessionCapturingStarter();
            var outcome = await launch.StartAsync(
                subject, request, description, starter, CancellationToken.None);

            outcome.Successful.Should().BeTrue();
            starter.SeenPath.Should().Be(leasePath);
            starter.SeenContent.Should().Contain("\"access_token\":\"host-token\"");
            sessions.MaterializedPaths.Should().Equal(leasePath);
            sessions.GetCalls.Should().Be(0,
                "using the host lease must not fall back to GetAsync and a local write");
            sessions.Lease.Should().NotBeNull();
            sessions.Lease!.Disposed.Should().BeTrue();
            sessions.Lease.DisposeCount.Should().Be(1);
            File.Exists(leasePath).Should().BeFalse("disposing the lease removes the host file");
            Directory.EnumerateFiles(sessionDirectory).Should().BeEmpty(
                "SunriseLaunch must not write a local session file when the host owns it");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StartDisposesTheHostLeaseWhenTheProcessDoesNotStart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"re-sunrise-host-session-{Guid.NewGuid():n}");
        var home = Path.Combine(root, "home");
        var leasePath = Path.Combine(root, "sessions", "session.json");
        Directory.CreateDirectory(home);
        try
        {
            var launcher = new FakeLauncher();
            launcher.Instances[1] = launcher.Instances[1] with { Home = home };
            var sessions = new HostLeaseSessions(leasePath);
            var launch = new SunriseLaunch(launcher, new FakeGames(), sessions);
            var subject = new EntityRef(SunrisePlugin.Kind, "demo");
            var request = new LaunchRequest(Identity: null);
            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);

            var start = () => launch.StartAsync(
                subject, request, description, new ThrowingStarter(), CancellationToken.None);

            await start.Should().ThrowAsync<IOException>();
            sessions.Lease.Should().NotBeNull();
            sessions.Lease!.Disposed.Should().BeTrue();
            sessions.Lease.DisposeCount.Should().Be(1);
            File.Exists(leasePath).Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private sealed class HostLeaseSessions(string reservedPath) : ISunriseSessionSource
    {
        public int ReservedCount { get; private set; }

        public int GetCalls { get; private set; }

        public List<string> MaterializedPaths { get; } = [];

        public TestLease? Lease { get; private set; }

        public Task<bool> CanProvideAsync(CancellationToken ct) => Task.FromResult(true);

        public Task<SunriseSession?> GetAsync(CancellationToken ct)
        {
            GetCalls++;
            return Task.FromResult<SunriseSession?>(new SunriseSession(
                "Alex", "069a79f4-44e9-4726-a5be-fca90e38aaf5", "local-token", "msa"));
        }

        public Task<SunriseSessionFileReservation?> ReserveSessionFileAsync(CancellationToken ct)
        {
            ReservedCount++;
            return Task.FromResult<SunriseSessionFileReservation?>(
                new SunriseSessionFileReservation(reservedPath));
        }

        public Task<ISunriseSessionFileLease?> MaterializeSessionFileAsync(
            string path,
            CancellationToken ct)
        {
            MaterializedPaths.Add(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(
                path,
                "{\"name\":\"Alex\",\"uuid\":\"069a79f4-44e9-4726-a5be-fca90e38aaf5\","
                + "\"access_token\":\"host-token\",\"user_type\":\"msa\"}");
            Lease = new TestLease(path);
            return Task.FromResult<ISunriseSessionFileLease?>(Lease);
        }
    }

    private sealed class TestLease(string path) : ISunriseSessionFileLease
    {
        public string Path { get; } = path;

        public int DisposeCount { get; private set; }

        public bool Disposed => DisposeCount > 0;

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            try
            {
                File.Delete(Path);
            }
            catch (IOException)
            {
            }
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HostSessionCapturingStarter : IProcessStarter
    {
        public string? SeenPath { get; private set; }

        public string? SeenContent { get; private set; }

        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            SeenPath = spec.Environment["SUNRISE_SESSION_FILE"];
            SeenContent = File.ReadAllText(SeenPath!);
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

    private sealed class ThrowingStarter : IProcessStarter
    {
        public Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct) =>
            throw new IOException("process host unavailable");
    }
}
