using FluentAssertions;
using Re.Accounts;
using Re.Eco.Minecraft;

namespace Re.Module.Minecraft.Tests;

/// <summary>The game status publishes selected-account health facts from the shared account session
/// broker without exposing credentials: fresh, expired, needs-sign-in and no-account states.</summary>
public sealed class MinecraftAccountHealthTests
{
    [Fact]
    public async Task FreshSelectedAccountPublishesHealthFacts()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var expiry = DateTimeOffset.UtcNow.AddHours(2);
        var account = await SeedAccountAsync(fixture, "fresh", expiry, "cred-1");
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.SelectedAccountId.Should().Be(account.Id);
        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Fresh);
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
        status.Facts.Should().NotContainKey("accountNext");
    }

    [Fact]
    public async Task ExpiredSelectedAccountPublishesBrokerHealth()
    {
        var expiry = DateTimeOffset.UtcNow.AddMinutes(-5);
        string? capabilitySeen = null;
        await using var fixture = await MinecraftModuleFixture.StartAsync(
            accountHealth: (_, capability) =>
            {
                capabilitySeen = capability;
                return new AccountHealth(AccountHealthStates.Expired, expiry, CanRefresh: true);
            });
        await SeedAccountAsync(fixture, "expired", expiry, "cred-1");
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        capabilitySeen.Should().Be(MinecraftLaunch.SessionCapability);
        status.Facts["accountHealth"].Should().Be(AccountHealthStates.Expired);
        status.Facts["accountRefreshable"].Should().Be("yes");
        status.Facts["accountExpiry"].Should().Be(expiry.ToString("O"));
    }

    [Fact]
    public async Task AccountWithoutCredentialPublishesSignInRequiredAndNextCommand()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        await fixture.SelectMicrosoftAccountAsync("Alex", withCredential: false);
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.Facts["accountHealth"].Should().Be(AccountHealthStates.NeedsSignIn);
        status.Facts["accountRefreshable"].Should().Be("no");
        status.Facts["accountNext"].Should().Be("rl account login microsoft");
        status.Facts["accountExpiry"].Should().Be(string.Empty);
    }

    [Fact]
    public async Task NoSelectedAccountPublishesNoAccountHealthFacts()
    {
        await using var fixture = await MinecraftModuleFixture.StartAsync();
        var game = fixture.Host.Games.Single();

        var status = await game.InspectAsync();

        status.SelectedAccountId.Should().BeNull();
        status.Facts.Should().NotContainKey("accountHealth");
        status.Facts.Should().NotContainKey("accountExpiry");
        status.Facts.Should().NotContainKey("accountRefreshable");
        status.Facts.Should().NotContainKey("accountNext");
    }

    private static async Task<Account> SeedAccountAsync(
        MinecraftModuleFixture fixture,
        string name,
        DateTimeOffset? expiry,
        string? credentialHandle)
    {
        var profileId = Guid.NewGuid().ToString();
        var account = new Account
        {
            Id = $"microsoft:{name}",
            Provider = AccountProviders.Microsoft,
            Username = name,
            ProfileId = profileId,
            Profiles = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["minecraft:java"] = profileId,
            },
            ExpiryUtc = expiry,
            CredentialHandle = credentialHandle,
        };
        await fixture.Accounts.Repository.SaveAsync(account);
        await fixture.Accounts.Repository.SelectAsync(account.Id, "minecraft");
        return account;
    }
}
