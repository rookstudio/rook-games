using Re.Accounts;

namespace Re.Eco.SS14;

/// <summary>The SS14 account surface over the launcher's shared account directory and session
/// broker. It never stores a token itself: the account service owns the credential, and a launch
/// asks the host-owned account launch workflow for the projected secret placeholder. Interactive
/// sign-in and server refresh need the host-only registrar and provider; when either is absent
/// (for example in a guest module) they refuse with the existing typed account refusal.</summary>
public sealed class SS14Accounts(
    IAccountDirectory? directory,
    IAccountSessionBroker? sessions,
    IAccountRegistrar? registrar = null,
    IAccountProvider? provider = null,
    AccountProviderRegistry? providers = null)
{
    /// <summary>The consumer id account selection is bound to.</summary>
    public const string Consumer = "ss14";

    /// <summary>The official provider id registered by the SS14 account provider component.</summary>
    public const string ProviderId = "ss14";

    /// <summary>The capability an SS14 account session issues.</summary>
    public const string Capability = "ss14:session";

    /// <summary>The named session material the SS14 provider derives from the access token.</summary>
    public const string AccessTokenMaterial = "access-token";

    /// <summary>Whether the accounts module is installed and can persist a sign-in.</summary>
    public bool CanSignIn => registrar is not null && directory is not null && ResolveProvider() is not null;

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

    /// <summary>Signs in through the installed SS14 account provider, stores the account through
    /// the shared account service and selects it for SS14. The password is passed only to the
    /// provider prompt and never stored.</summary>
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
        var activeProvider = ResolveProvider()
            ?? throw new SS14Exception(
                "ss14.provider-unavailable",
                "The SS14 account provider is not loaded; the game package's account component "
                + "is unavailable in this placement.");
        AccountLoginResult login;
        try
        {
            login = await activeProvider.LoginAsync(
                new AccountLoginRequest((_, _) => Task.CompletedTask)
                {
                    AskCredentials = (_, _) => Task.FromResult<AccountCredentialInput?>(
                        new AccountCredentialInput(username, password, tfaCode)),
                    AskSecret = tfaCode is null
                        ? null
                        : (_, _, _) => Task.FromResult<string?>(tfaCode),
                },
                ct).ConfigureAwait(false);
        }
        catch (AccountProviderException exception)
        {
            throw new SS14Exception(exception.Code, exception.Message, exception);
        }
        var account = await registrar.AddAsync(ProviderId, login, ct).ConfigureAwait(false);
        await directory.SelectAsync(account.Id, Consumer, ct).ConfigureAwait(false);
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

    /// <summary>Removes one account and its stored credential through the shared account
    /// service. The remote token expires on its own.</summary>
    public async Task<bool> SignOutAsync(string reference, CancellationToken ct = default)
    {
        if (registrar is null || directory is null)
        {
            throw new SS14Exception(
                "ss14.accounts-unavailable",
                "The launcher account module is not installed.");
        }
        var account = await ResolveAsync(reference, ct).ConfigureAwait(false);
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
        return sessions.GetHealth(account, Capability);
    }

    private IAccountProvider? ResolveProvider() =>
        provider ?? providers?.Find(ProviderId);

    private bool IsSs14(Account account) =>
        sessions is not null && sessions.Supports(account, Capability);
}
