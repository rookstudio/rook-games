using Re.Accounts;

namespace Re.Eco.SS14;

/// <summary>The SS14 account surface over the launcher's shared account directory and secret
/// broker. It never stores a token itself: the account service owns the credential, and a launch
/// only receives a projected secret reference.</summary>
public sealed class SS14Accounts(
    IAccountDirectory? directory,
    IAccountSessionBroker? sessions,
    SS14AuthClient auth,
    IAccountRegistrar? registrar = null,
    SS14AccountProvider? provider = null)
{
    /// <summary>The consumer id account selection is bound to.</summary>
    public const string Consumer = SS14AuthClient.ProviderId;

    private readonly SS14AccountProvider _provider = provider ?? new SS14AccountProvider(auth);

    /// <summary>Whether the accounts module is installed and can persist a sign-in.</summary>
    public bool CanSignIn => registrar is not null && directory is not null;

    /// <summary>Whether the shared account directory is available.</summary>
    public bool Available => directory is not null && sessions is not null;

    /// <summary>Every SS14 account in stable id order.</summary>
    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
        directory is null || sessions is null
            ? []
            : [.. (await directory.ListAsync(ct).ConfigureAwait(false))
                .Where(IsSs14)
                .OrderBy(account => account.Id, StringComparer.Ordinal)];

    /// <summary>The account selected for SS14, falling back to the launcher-wide selection only
    /// when it advertises the SS14 session capability.</summary>
    public async Task<Account?> SelectedAsync(CancellationToken ct = default)
    {
        if (directory is null || sessions is null)
            return null;
        var selected = await directory.GetSelectedAsync(Consumer, ct).ConfigureAwait(false);
        if (selected is not null)
            return IsSs14(selected) ? selected : null;
        var fallback = await directory.GetSelectedAsync("default", ct).ConfigureAwait(false);
        return fallback is not null && IsSs14(fallback)
            ? fallback
            : null;
    }

    /// <summary>Resolves an account by id, display name, or the SS14 selection.</summary>
    public async Task<Account> ResolveAsync(
        string? reference,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return await SelectedAsync(ct).ConfigureAwait(false)
                ?? throw new SS14Exception(
                    "ss14.account-missing",
                    "No SS14 account is selected. Run: rl ss14 account add --username NAME");
        }
        if (directory is null)
            throw new SS14Exception("ss14.accounts-unavailable", "The launcher account module is not installed.");
        var account = sessions is null
            ? null
            : await directory.ResolveAsync(reference.Trim(), ct).ConfigureAwait(false);
        if (account is null || !IsSs14(account))
        {
            throw new SS14Exception(
                "ss14.account-missing",
                $"No SS14 account matches '{reference}'.");
        }
        return account;
    }

    /// <summary>Signs in through the SS14 provider's authentication path, stores the account
    /// through the shared account service and selects it for SS14. The password is passed only to
    /// the provider and never stored.</summary>
    public async Task<Account> SignInAsync(
        string username,
        string password,
        string? tfaCode = null,
        CancellationToken ct = default)
    {
        if (registrar is null || directory is null)
        {
            throw new SS14Exception(
                "ss14.accounts-unavailable",
                "The launcher account module is not installed; install the 'accounts' module first.");
        }
        AccountLoginResult login;
        try
        {
            login = await _provider.AuthenticateAsync(username, password, tfaCode, ct)
                .ConfigureAwait(false);
        }
        catch (AccountProviderException exception)
        {
            throw new SS14Exception(exception.Code, exception.Message, exception);
        }
        var account = await registrar.AddAsync(
            SS14AuthClient.ProviderId,
            login,
            ct).ConfigureAwait(false);
        await directory!.SelectAsync(account.Id, Consumer, ct).ConfigureAwait(false);
        return account;
    }

    /// <summary>Refreshes one SS14 account through the shared account service.</summary>
    public async Task<Account> RefreshAsync(string reference, CancellationToken ct = default)
    {
        if (registrar is null || directory is null)
        {
            throw new SS14Exception(
                "ss14.accounts-unavailable",
                "The launcher account module is not installed.");
        }
        var account = await ResolveAsync(reference, ct).ConfigureAwait(false);
        var refreshed = await registrar.RefreshAsync(account.Id, ct).ConfigureAwait(false);
        return refreshed.Account;
    }

    /// <summary>Selects an account for the SS14 consumer.</summary>
    public async Task<Account> SelectAsync(string reference, CancellationToken ct = default)
    {
        var account = await ResolveAsync(reference, ct).ConfigureAwait(false);
        await directory!.SelectAsync(account.Id, Consumer, ct).ConfigureAwait(false);
        return account;
    }

    /// <summary>Removes one account and its provider credential after a best-effort server
    /// logout.</summary>
    public async Task<bool> SignOutAsync(string reference, CancellationToken ct = default)
    {
        if (registrar is null || directory is null)
        {
            throw new SS14Exception(
                "ss14.accounts-unavailable",
                "The launcher account module is not installed.");
        }
        var account = await ResolveAsync(reference, ct).ConfigureAwait(false);
        try
        {
            var session = await sessions!.AcquireAsync(
                account, SS14AuthClient.Capability, ct).ConfigureAwait(false);
            var token = await sessions.ReadAccessTokenAsync(session, ct).ConfigureAwait(false);
            await auth.LogoutAsync(token, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is AccountProviderException
            or SS14Exception)
        {
            // Local removal is still the user's intent; the server token expires on its own.
        }
        await registrar.LogoutAsync(account.Id, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Reads the shared broker's conservative health for one account and the SS14
    /// capability. The broker owns expiry and refresh policy; this adapter never invents a rule.
    /// Returns null when no account or broker is available.</summary>
    public AccountHealth? Health(Account? account)
    {
        if (account is null || sessions is null)
            return null;
        return sessions.GetHealth(account, SS14AuthClient.Capability);
    }

    /// <summary>Acquires one launch session, refreshing an expiring token first.</summary>
    public Task<AccountSession> AcquireAsync(Account account, CancellationToken ct = default) =>
        sessions is null
            ? throw new SS14Exception(
                "ss14.accounts-unavailable",
                "The launcher account module is not installed.")
            : sessions.AcquireAsync(account, SS14AuthClient.Capability, ct);

    private bool IsSs14(Account account) =>
        sessions is not null && sessions.Supports(account, SS14AuthClient.Capability);
}
