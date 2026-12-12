using System.Net.Sockets;
using FluentAssertions;
using Re.Abi;
using Re.Eco.Hytale;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineNodeTests
{
    [Fact]
    public async Task RunsAndStopsThroughTheControlSecret()
    {
        var root = TestTree.Root();
        try
        {
            var data = Path.Combine(root, "auth");
            using var certificates = new HytaleOfflineCertificates(data);
            var tokens = new HytaleOfflineTokens(FreePort(), Path.Combine(data, "token-key.json"));
            await using var node = new HytaleOfflineNode(tokens, certificates, data);
            var run = node.RunAsync(CancellationToken.None);
            await WaitUntilAsync(() => node.IsRunningAsync());

            var state = node.ReadState();
            state.Should().NotBeNull();
            state!.ProcessId.Should().Be(Environment.ProcessId);
            state.Port.Should().Be(tokens.Port);
            File.Exists(node.SecretPath).Should().BeTrue();
            if (!OperatingSystem.IsWindows())
            {
                File.GetUnixFileMode(node.SecretPath).Should().Be(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var stop = await node.StopAsync();
            stop.Ok.Should().BeTrue(stop.Detail);
            await run.WaitAsync(TimeSpan.FromSeconds(5));
            node.ReadState().Should().BeNull();
            File.Exists(node.SecretPath).Should().BeFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LaunchAttachesToTheRunningNodeInsteadOfBindingASecondListener()
    {
        var root = TestTree.Root();
        try
        {
            var (game, instance, profile) = TestTree.Instance(root);
            var data = Path.Combine(root, "auth");
            using var certificates = new HytaleOfflineCertificates(data);
            var tokens = new HytaleOfflineTokens(FreePort(), Path.Combine(data, "token-key.json"));
            await using var node = new HytaleOfflineNode(tokens, certificates, data);
            var run = node.RunAsync(CancellationToken.None);
            await WaitUntilAsync(() => node.IsRunningAsync());

            var launch = new HytaleOfflineLaunch(
                game,
                tokens,
                certificates,
                () => false,
                node: node);
            launch.AcceptPatch = true;
            var subject = new EntityRef(HytaleOfflinePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id));
            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);
            var approved = description with
            {
                Secrets = new Dictionary<string, SecretRef>(StringComparer.Ordinal)
                {
                    [HytaleOfflineLaunch.IdentityTokenPlaceholder] = new("identity"),
                    [HytaleOfflineLaunch.SessionTokenPlaceholder] = new("session"),
                },
            };
            var starter = new RecordingStarter();

            var outcome = await launch.StartAsync(
                subject,
                request,
                approved,
                starter,
                CancellationToken.None);

            outcome.Started.Should().BeTrue();
            starter.Spec.Should().NotBeNull();
            (await node.IsRunningAsync()).Should().BeTrue();
            (await node.StopAsync()).Ok.Should().BeTrue();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (await condition())
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }
        throw new TimeoutException("The local Hytale node did not become ready.");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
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
}
