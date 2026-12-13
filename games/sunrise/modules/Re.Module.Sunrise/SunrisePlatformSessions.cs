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

    /// <summary>The account Sunrise acts on: an explicit Sunrise selection wins; otherwise the
    /// first capable selection among the shared Minecraft and launcher-wide bindings, so a person
    /// who signed in once for Minecraft does not have to select the same account twice.</summary>
    private async Task<Account?> SelectedAsync(CancellationToken ct)
    {
        var explicitSelection = await accounts.GetSelectedAsync("sunrise", ct)
            .ConfigureAwait(false);
        if (explicitSelection is not null)
            return explicitSelection;

        var minecraft = await accounts.GetSelectedAsync("minecraft", ct).ConfigureAwait(false);
        var fallback = await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false);
        return Capable(minecraft) ? minecraft
            : Capable(fallback) ? fallback
            : minecraft ?? fallback;
    }

    private bool Capable(Account? account) =>
        account is { IsOffline: false } && sessions.Supports(account, Capability);

    public async Task<SunriseSharedAccount?> SelectedAccountAsync(CancellationToken ct)
    {
        var account = await SelectedAsync(ct).ConfigureAwait(false);
        return account is null || account.IsOffline
            ? null
            : new SunriseSharedAccount(account.Id, account.Username);
    }

    public async Task<bool> CanProvideAsync(CancellationToken ct) =>
        Capable(await SelectedAsync(ct).ConfigureAwait(false));

    public async Task<SunriseSession?> GetAsync(CancellationToken ct)
    {
        var account = await SelectedAsync(ct).ConfigureAwait(false);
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
