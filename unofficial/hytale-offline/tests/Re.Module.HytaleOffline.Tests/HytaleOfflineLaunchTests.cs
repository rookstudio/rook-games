using FluentAssertions;
using Re.Abi;
using Re.Eco.Hytale;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Module.HytaleOffline.Tests;

public sealed class HytaleOfflineLaunchTests
{
    [Fact]
    public async Task DescribesAuthenticatedModeWithSecretPlaceholders()
    {
        var root = TestTree.Root();
        try
        {
            var (game, instance, profile) = TestTree.Instance(root);
            using var certificates = new HytaleOfflineCertificates(Path.Combine(root, "auth"));
            var tokens = new HytaleOfflineTokens();
            var launch = new HytaleOfflineLaunch(game, tokens, certificates, () => false);
            var subject = new EntityRef(HytaleOfflinePlugin.Kind, instance.Id);

            var description = await launch.DescribeAsync(
                subject,
                new LaunchRequest(LaunchIdentity.Named(profile.Id)),
                CancellationToken.None);

            description.Arguments.Should().ContainInOrder(
                "--auth-mode", "authenticated",
                "--uuid", profile.Uuid,
                "--identity-token", HytaleOfflineLaunch.IdentityTokenPlaceholder,
                "--session-token", HytaleOfflineLaunch.SessionTokenPlaceholder);
            description.Environment["SSL_CERT_FILE"].Should().Be(certificates.CaPemPath);
            description.Environment["JAVA_TOOL_OPTIONS"].Should().Contain(
                certificates.JavaTrustStorePath);
            description.Caveat.Should().Contain("UNOFFICIAL");
            description.Secrets.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AddsTheOptionalServerAuthAgentToTheEnvironment()
    {
        var root = TestTree.Root();
        try
        {
            var (game, instance, profile) = TestTree.Instance(root);
            var agent = Path.Combine(root, "dualauth-agent.jar");
            File.WriteAllBytes(agent, [0x50, 0x4b, 0x03, 0x04]);
            using var certificates = new HytaleOfflineCertificates(Path.Combine(root, "auth"));
            var tokens = new HytaleOfflineTokens();
            var launch = new HytaleOfflineLaunch(
                game,
                tokens,
                certificates,
                () => false,
                agent);
            launch.SetAgent(null);
            launch.AgentPath.Should().Be(agent);

            var description = await launch.DescribeAsync(
                new EntityRef(HytaleOfflinePlugin.Kind, instance.Id),
                new LaunchRequest(LaunchIdentity.Named(profile.Id)),
                CancellationToken.None);

            description.Environment["JAVA_TOOL_OPTIONS"].Should().StartWith(
                $"-javaagent:\"{agent}\" ");
            description.Environment["HYTALE_AUTH_DOMAIN"].Should().Be("127.0.0.1:8443");
            description.Environment["HYTALE_TRUST_ALL_ISSUERS"].Should().Be("true");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesToStartWithoutPatchConsent()
    {
        var root = TestTree.Root();
        try
        {
            var (game, instance, profile) = TestTree.Instance(root);
            using var certificates = new HytaleOfflineCertificates(Path.Combine(root, "auth"));
            var tokens = new HytaleOfflineTokens();
            var launch = new HytaleOfflineLaunch(game, tokens, certificates, () => false);
            var subject = new EntityRef(HytaleOfflinePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(profile.Id));
            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);
            using var vault = new LocalSecretVault();
            var identity = await vault.StoreAsync("identity");
            var session = await vault.StoreAsync("session");
            var approved = description with
            {
                Secrets = new Dictionary<string, SecretRef>(StringComparer.Ordinal)
                {
                    [HytaleOfflineLaunch.IdentityTokenPlaceholder] = identity,
                    [HytaleOfflineLaunch.SessionTokenPlaceholder] = session,
                },
            };

            var start = () => launch.StartAsync(
                subject,
                request,
                approved,
                new RecordingStarter(),
                CancellationToken.None);

            await start.Should().ThrowAsync<HytaleOfflineException>()
                .WithMessage("*--accept-client-patch*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
