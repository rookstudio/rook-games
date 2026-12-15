using FluentAssertions;
using Re.Accounts;
using Re.Module.Testing;

namespace Re.Eco.Hytale.Tests.Accounts;

public sealed class HytaleAccountsTests
{
    [Fact]
    public async Task SelectionPrefersTheHytaleConsumerBinding()
    {
        var consumer = AccountTestData.Hytale();
        var other = AccountTestData.Other();
        var directory = new FakeAccountDirectory
        {
            ConsumerBinding = consumer,
            DefaultSelection = other,
        };
        directory.Accounts.AddRange([consumer, other]);
        var surface = new HytaleAccounts(directory, BrokerFor(consumer));

        var selected = await surface.SelectedAsync();

        selected.Should().BeSameAs(consumer);
    }

    [Fact]
    public async Task SelectionFallsBackToTheDefaultOnlyWhenItIsCapable()
    {
        var hytale = AccountTestData.Hytale();
        var other = AccountTestData.Other();
        var fallbackDirectory = new FakeAccountDirectory
        {
            ConsumerBinding = other,
            DefaultSelection = hytale,
        };
        fallbackDirectory.Accounts.AddRange([hytale, other]);
        var fallback = new HytaleAccounts(fallbackDirectory, BrokerFor(hytale));

        (await fallback.SelectedAsync()).Should().BeSameAs(hytale);

        var refusedDirectory = new FakeAccountDirectory
        {
            ConsumerBinding = other,
            DefaultSelection = other,
        };
        refusedDirectory.Accounts.AddRange([hytale, other]);
        var refused = new HytaleAccounts(refusedDirectory, BrokerFor(hytale));

        (await refused.SelectedAsync()).Should().BeNull();
    }

    [Fact]
    public async Task SelectionUsesCapabilityNotProviderId()
    {
        var partner = AccountTestData.Hytale() with
        {
            Id = "partner:steve",
            Provider = "partner",
        };
        var directory = new FakeAccountDirectory { ConsumerBinding = partner };
        directory.Accounts.Add(partner);
        var supported = new HytaleAccounts(directory, BrokerFor(partner));
        var unsupported = new HytaleAccounts(
            directory,
            new CapabilitySessionBroker((_, _) => false));

        (await supported.SelectedAsync()).Should().BeSameAs(partner);
        (await unsupported.SelectedAsync()).Should().BeNull();
        await FluentActions.Awaiting(() => unsupported.ResolveAsync(partner.Id))
            .Should().ThrowAsync<AccountProviderException>()
            .Where(exception => exception.Code == "not-found");
    }

    [Fact]
    public async Task MissingAccountModulesDegradeToUnavailable()
    {
        var surface = new HytaleAccounts(directory: null, sessions: null);
        var other = AccountTestData.Other();
        var directory = new FakeAccountDirectory { DefaultSelection = other };
        directory.Accounts.Add(other);
        var resolving = new HytaleAccounts(directory, sessions: null);

        surface.Available.Should().BeFalse();
        (await surface.ListAsync()).Should().BeEmpty();
        (await surface.SelectedAsync()).Should().BeNull();
        var unavailable = await FluentActions.Awaiting(() => surface.ResolveAsync(other.Id))
            .Should().ThrowAsync<AccountProviderException>();
        unavailable.Which.Code.Should().Be("unavailable");
        var notHytale = await FluentActions.Awaiting(() => resolving.ResolveAsync(other.Id))
            .Should().ThrowAsync<AccountProviderException>();
        notHytale.Which.Code.Should().Be("not-found");
    }

    private static CapabilitySessionBroker BrokerFor(params Account[] supported) =>
        new((account, capability) =>
            capability == HytaleAccounts.Capability
            && supported.Any(item => string.Equals(item.Id, account.Id, StringComparison.Ordinal)));

    [Fact]
    public async Task AcquiresAProviderLeaseForTheGameSessionCapability()
    {
        var accounts = new TestAccounts();
        var provider = new SessionProvider();
        accounts.Providers.Register(provider);
        var handle = await accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "access-token" }));
        var account = AccountTestData.Hytale() with
        {
            CredentialHandle = handle.Value,
            ExpiryUtc = DateTimeOffset.UtcNow.AddHours(1),
        };
        await accounts.Repository.SaveAsync(account);
        var surface = new HytaleAccounts(accounts.Repository, accounts.Service);

        var lease = await surface.AcquireGameSessionAsync(account);

        lease.Materials.Select(material => material.Name)
            .Should().Equal("identity-token", "session-token");
        provider.CapabilitySeen.Should().Be(HytaleAccounts.Capability);
        await lease.DisposeAsync();
        (await accounts.Vault.UseAsync(handle, value => Task.FromResult(value)))
            .Should().NotBeNullOrWhiteSpace("the account credential is not leased material");
    }

    private sealed class SessionProvider : IAccountProvider, IAccountSessionProvider
    {
        public string Id => "hytale";
        public string DisplayName => "Hytale";
        public IReadOnlyCollection<string> Capabilities => [HytaleAccounts.Capability];
        public string? CapabilitySeen { get; private set; }

        public Task<AccountLoginResult> LoginAsync(
            AccountLoginRequest request,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountLoginResult> RefreshAsync(
            Account account,
            AccountCredential current,
            CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AccountSessionResult> CreateSessionAsync(
            Account account,
            string accessToken,
            AccountSessionRequest request,
            CancellationToken ct = default)
        {
            CapabilitySeen = request.Capability;
            return Task.FromResult(new AccountSessionResult(
                [
                    new AccountSessionValue("identity-token", "identity-value"),
                    new AccountSessionValue("session-token", "session-value"),
                ]));
        }
    }
}
