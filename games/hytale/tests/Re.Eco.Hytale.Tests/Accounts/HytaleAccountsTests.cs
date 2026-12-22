using FluentAssertions;
using Re.Accounts;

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
}
