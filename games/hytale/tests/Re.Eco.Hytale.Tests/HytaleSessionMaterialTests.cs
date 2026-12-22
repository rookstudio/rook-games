using FluentAssertions;
using Re.Accounts;
using Re.Application.Launching;
using Re.Eco.Hytale;
using Re.Eco.Hytale.Tests.Accounts;
using Re.Module.Hytale;
using Re.Module.Testing;

namespace Re.Eco.Hytale.Tests;

public sealed class HytaleSessionMaterialTests
{
    [Fact]
    public async Task MapsProviderNamesToTheTwoClientPlaceholders()
    {
        var accounts = new TestAccounts();
        accounts.Providers.Register(new SessionProvider(
            new AccountSessionValue("identity-token", "identity-value"),
            new AccountSessionValue("session-token", "session-value")));
        var account = await SeedAsync(accounts);
        await using var mapped = await AccountLaunchMaterials.AcquireAsync(
            accounts.Service,
            account,
            MaterialRequest(account));

        mapped.Materials.Select(material => material.Placeholder).Should().Equal(
            HytaleLaunch.IdentityTokenPlaceholder,
            HytaleLaunch.SessionTokenPlaceholder);
        mapped.Materials.Should().OnlyContain(
            material => material.Source != null);
    }

    [Fact]
    public async Task RefusesAnIncompleteProviderResult()
    {
        var accounts = new TestAccounts();
        accounts.Providers.Register(new SessionProvider(
            new AccountSessionValue("identity-token", "identity-value")));
        var account = await SeedAsync(accounts);
        var map = () => AccountLaunchMaterials.AcquireAsync(
            accounts.Service,
            account,
            MaterialRequest(account));

        await map.Should().ThrowAsync<AccountProviderException>()
            .Where(exception => exception.Code == "session-material-missing");
    }

    private static AccountLaunchMaterialRequest MaterialRequest(Account account) =>
        new(
            account.Id,
            HytaleAccounts.Capability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["identity-token"] = HytaleLaunch.IdentityTokenPlaceholder,
                ["session-token"] = HytaleLaunch.SessionTokenPlaceholder,
            });

    private static async Task<Account> SeedAsync(TestAccounts accounts)
    {
        var handle = await accounts.Vault.StoreAsync(AccountCredentialCodec.Serialize(
            new AccountCredential { AccessToken = "access-token" }));
        var account = AccountTestData.Hytale() with
        {
            CredentialHandle = handle.Value,
            ExpiryUtc = DateTimeOffset.UtcNow.AddHours(1),
        };
        await accounts.Repository.SaveAsync(account);
        return account;
    }

    private sealed class SessionProvider(params AccountSessionValue[] values)
        : IAccountProvider, IAccountSessionProvider
    {
        public string Id => "hytale";
        public string DisplayName => "Hytale";
        public IReadOnlyCollection<string> Capabilities => [HytaleAccounts.Capability];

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
            CancellationToken ct = default) =>
            Task.FromResult(new AccountSessionResult(values));
    }
}
