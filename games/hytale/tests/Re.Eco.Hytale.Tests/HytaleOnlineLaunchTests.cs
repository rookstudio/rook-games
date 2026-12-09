using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests.Accounts;
using Re.Kernel.Contracts;
using Re.Testing;
using Re.Vocab.Core;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleOnlineLaunchTests
{
    [Fact]
    public async Task DescribesOnlineWithoutMintingTokensOrSecrets()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance, account, accounts) = await PrepareAsync(root);
            var launch = new HytaleLaunch(game, () => false, accounts);

            var description = await launch.DescribeAsync(
                new EntityRef(HytalePlugin.Kind, instance.Id),
                new LaunchRequest(LaunchIdentity.Default, Offline: false),
                CancellationToken.None);

            description.Arguments.Should().ContainInOrder(
                "--auth-mode", "authenticated",
                "--uuid", account.ProfileId!,
                "--identity-token", HytaleLaunch.IdentityTokenPlaceholder,
                "--session-token", HytaleLaunch.SessionTokenPlaceholder);
            description.Arguments.Should().NotContain("id-token");
            description.Arguments.Should().NotContain("session-token");
            description.Secrets.Should().BeEmpty();
            description.Caveat.Should().Be(HytaleLaunch.OnlineCaveat);
            description.Play!.AccountId.Should().Be(account.Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task StartsWithTheApprovedSecretRefsWithoutOwningTheLease()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance, account, accounts) = await PrepareAsync(root);
            var launch = new HytaleLaunch(game, () => false, accounts);
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(account.Id), Offline: false);
            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);

            var vault = new MemoryVault();
            var identity = await vault.StoreAsync("id-token");
            var session = await vault.StoreAsync("session-token");
            var approved = description with
            {
                Secrets = new Dictionary<string, SecretRef>(StringComparer.Ordinal)
                {
                    [HytaleLaunch.IdentityTokenPlaceholder] = identity,
                    [HytaleLaunch.SessionTokenPlaceholder] = session,
                },
            };
            var starter = new RecordingStarter(vault);

            var outcome = await launch.StartAsync(
                subject, request, approved, starter, CancellationToken.None);

            outcome.Started.Should().BeTrue();
            starter.Spec.Should().NotBeNull();
            var spec = starter.Spec!;
            spec.Arguments.Should().Equal(description.Arguments);
            spec.Secrets.Keys.Should().BeEquivalentTo(
                [HytaleLaunch.IdentityTokenPlaceholder, HytaleLaunch.SessionTokenPlaceholder]);
            starter.Values[HytaleLaunch.IdentityTokenPlaceholder].Should().Be("id-token");
            starter.Values[HytaleLaunch.SessionTokenPlaceholder].Should().Be("session-token");
            spec.Censor.Should().BeEmpty(
                "the process supervisor adds resolved secret values to the censor map");
            vault.Count.Should().Be(2,
                "the platform launch workflow owns the lease and disposes it after the start");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RefusesAnOnlineStartWithoutApprovedSessionMaterial()
    {
        var root = TestTree.NewRoot();
        try
        {
            var (game, instance, account, accounts) = await PrepareAsync(root);
            var launch = new HytaleLaunch(game, () => false, accounts);
            var subject = new EntityRef(HytalePlugin.Kind, instance.Id);
            var request = new LaunchRequest(LaunchIdentity.Named(account.Id), Offline: false);
            var description = await launch.DescribeAsync(subject, request, CancellationToken.None);

            var start = () => launch.StartAsync(
                subject,
                request,
                description,
                new RecordingStarter(new MemoryVault()),
                CancellationToken.None);

            await start.Should().ThrowAsync<HytaleException>()
                .WithMessage("*missing its game-session material*");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<(
        HytaleGame Game,
        HytaleInstance Instance,
        Account Account,
        HytaleAccounts Accounts)> PrepareAsync(string root)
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
        await state.AddProfileAsync("Player", null, select: true);
        var game = new HytaleGame(
            state,
            new HytaleDiscovery(new HytaleDiscoveryOptions(
                GameDirectory: gameDirectory,
                Home: root,
                XdgDataHome: Path.Combine(root, "xdg"))),
            TestTree.Probe(),
            () => false);

        var account = AccountTestData.Hytale();
        var directory = new FakeAccountDirectory
        {
            Accounts = { account },
            ConsumerBinding = account,
        };
        var accounts = new HytaleAccounts(directory, new FakeBroker());
        return (game, instance, account, accounts);
    }

    private sealed class FakeBroker : IAccountSessionBroker
    {
        public Task<AccountSession> AcquireAsync(
            Account account,
            IReadOnlyCollection<string> capabilities,
            CancellationToken ct = default) =>
            Task.FromResult<AccountSession>(null!);

        public bool Supports(Account account, string capability) => true;

        public Task<string> ReadAccessTokenAsync(
            AccountSession session,
            CancellationToken ct = default) =>
            Task.FromResult("launch-access");

        public Task<AccountSessionLease> AcquireMaterialAsync(
            Account account,
            string capability,
            IReadOnlyDictionary<string, string>? parameters = null,
            CancellationToken ct = default) =>
            throw new NotSupportedException("this direct launch test does not derive material");
    }

    private sealed class MemoryVault : ISecretVault
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private readonly object _gate = new();

        public int Count
        {
            get
            {
                lock (_gate)
                    return _values.Count;
            }
        }

        public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default)
        {
            var reference = new SecretRef(Guid.NewGuid().ToString("n"));
            lock (_gate)
                _values[reference.Value] = value;
            return Task.FromResult(reference);
        }

        public Task<T> UseAsync<T>(
            SecretRef reference,
            Func<string, Task<T>> use,
            CancellationToken ct = default)
        {
            string value;
            lock (_gate)
                value = _values[reference.Value];
            return use(value);
        }

        public Task DeleteAsync(SecretRef reference, CancellationToken ct = default)
        {
            lock (_gate)
                _values.Remove(reference.Value);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingStarter(ISecretVault vault) : IProcessStarter
    {
        public ProcessSpec? Spec { get; private set; }

        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public async Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            Spec = spec;
            foreach (var (placeholder, reference) in spec.Secrets)
                Values[placeholder] = await vault.UseAsync(reference, value => Task.FromResult(value));
            return new ProcessOutcome(
                true, true, 0, string.Empty, string.Empty, null, TimeSpan.Zero);
        }
    }
}
