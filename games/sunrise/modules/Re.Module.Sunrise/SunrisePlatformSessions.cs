using Re.Accounts;
using Re.Eco.Sunrise;

namespace Re.Module.Sunrise;

/// <summary>Projects a selected online account into the session shape Sunrise accepts. The account
/// module owns authentication and refresh; this adapter only requests the Minecraft Java capability
/// and reads the resulting token.</summary>
internal sealed class SunrisePlatformSessions(
    IAccountDirectory accounts,
    IAccountSessionBroker sessions) : ISunriseSessionSource
{
    private const string Capability = "minecraft:java-session";

    public async Task<SunriseSharedAccount?> SelectedAccountAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync("sunrise", ct).ConfigureAwait(false);
        return account is null || account.IsOffline
            ? null
            : new SunriseSharedAccount(account.Id, account.Username);
    }

    public async Task<bool> CanProvideAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync("sunrise", ct).ConfigureAwait(false);
        return account is { IsOffline: false }
            && sessions.Supports(account, Capability);
    }

    public async Task<SunriseSession?> GetAsync(CancellationToken ct)
    {
        var account = await accounts.GetSelectedAsync("sunrise", ct).ConfigureAwait(false);
        if (account is null || account.IsOffline)
            return null;

        try
        {
            var session = await sessions.AcquireAsync(account, Capability, ct)
                .ConfigureAwait(false);
            var accessToken = await sessions.ReadAccessTokenAsync(session, ct)
                .ConfigureAwait(false);
            return new SunriseSession(
                account.Username,
                account.ProfileId ?? account.Username,
                accessToken);
        }
        catch (AccountProviderException exception)
        {
            throw new InvalidOperationException(
                "The selected account cannot be used for online Sunrise: " + exception.Message
                + " Refresh it with: rl account refresh "
                + account.Username);
        }
    }
}
