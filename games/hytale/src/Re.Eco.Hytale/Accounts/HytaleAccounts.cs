using Re.Accounts;

namespace Re.Eco.Hytale;

/// <summary>The Hytale consumer over the account directory and session broker. It never stores a
/// credential itself: the broker refreshes and projects one access token, and the Hytale provider
/// exchanges it for a short-lived game-session lease at launch.</summary>
public sealed class HytaleAccounts
{
    /// <summary>The consumer binding Hytale owns in the account directory.</summary>
    public const string ConsumerId = "hytale";

    /// <summary>The provider id this component contributes for Hytale's own account provider.</summary>
    public const string ProviderId = "hytale";

    /// <summary>The capability a Hytale game session needs.</summary>
    public const string Capability = HytaleAccountProvider.GameSessionCapability;

    private readonly IAccountDirectory? _directory;
    private readonly IAccountSessionBroker? _sessions;

    /// <summary>Creates the Hytale account surface. Either dependency may be null when the account
    /// modules are not installed; <see cref="Available"/> then reports false.</summary>
    public HytaleAccounts(
        IAccountDirectory? directory,
        IAccountSessionBroker? sessions)
    {
        _directory = directory;
        _sessions = sessions;
    }

    /// <summary>Whether the account directory and session broker are both installed.</summary>
    public bool Available => _directory is not null && _sessions is not null;

    /// <summary>Reports provider-neutral health for one selected Hytale account without
    /// refreshing or revealing a credential. Returns null when no account or broker is available.</summary>
    public AccountHealth? Health(Account? account)
    {
        if (account is null || _sessions is null)
            return null;
        return _sessions.GetHealth(account, Capability);
    }

    /// <summary>Lists every stored account, regardless of provider.</summary>
    public async Task<IReadOnlyList<Account>> ListAsync(CancellationToken ct = default) =>
        _directory is null ? [] : await _directory.ListAsync(ct).ConfigureAwait(false);

    /// <summary>Returns the Hytale account selected for this consumer, then the default selection
    /// only when its provider advertises the Hytale game-session capability. A binding without
    /// that capability is never used for a Hytale session.</summary>
    public async Task<Account?> SelectedAsync(CancellationToken ct = default)
    {
        if (_directory is null || _sessions is null)
            return null;

        var binding = await _directory.GetBindingAsync(ConsumerId, ct).ConfigureAwait(false);
        if (binding?.AccountId is { Length: > 0 } bound
            && await _directory.GetAsync(bound, ct).ConfigureAwait(false) is { } account
            && SupportsGameSession(account))
        {
            return account;
        }

        var fallback = await _directory.GetSelectedAsync("default", ct).ConfigureAwait(false);
        return fallback is not null && SupportsGameSession(fallback) ? fallback : null;
    }

    /// <summary>Resolves a stored Hytale account by id or unique display name and refuses an
    /// unknown or incapable reference.</summary>
    public async Task<Account> ResolveAsync(string? reference, CancellationToken ct = default)
    {
        if (_directory is null)
        {
            throw new AccountProviderException(
                "unavailable", "The account directory is not installed.");
        }

        if (string.IsNullOrWhiteSpace(reference))
        {
            throw new AccountProviderException(
                "not-found", "No Hytale account reference was supplied.");
        }

        var account = await _directory.ResolveAsync(reference, ct).ConfigureAwait(false)
            ?? throw new AccountProviderException(
                "not-found", $"No account matches '{reference}'.");
        return SupportsGameSession(account)
            ? account
            : throw new AccountProviderException(
                "not-found",
                $"Account '{account.Id}' cannot provide a Hytale game session.");
    }

    /// <summary>Asks the provider for the official game-session values and returns an
    /// operation-scoped lease. The caller owns the lease and disposes it after the launch; the
    /// values never enter this facade.</summary>
    public async Task<AccountSessionLease> AcquireGameSessionAsync(
        Account account,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (_sessions is null)
        {
            throw new AccountProviderException(
                "unavailable", "The account session broker is not installed.");
        }
        if (!SupportsGameSession(account))
        {
            throw new AccountProviderException(
                "not-found", $"Account '{account.Id}' cannot provide a Hytale game session.");
        }
        return await _sessions
            .AcquireMaterialAsync(account, Capability, ct: ct)
            .ConfigureAwait(false);
    }

    /// <summary>Reads the account's vault access token for an official read (manifest or patch
    /// plan). The caller passes it only to an HTTPS request and never writes it to state or a log.</summary>
    public async Task<string?> ReadAccessTokenAsync(
        Account account,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        if (_sessions is null || !SupportsGameSession(account))
            return null;
        var session = await _sessions.AcquireAsync(account, Capability, ct).ConfigureAwait(false);
        return await _sessions.ReadAccessTokenAsync(session, ct).ConfigureAwait(false);
    }

    /// <summary>Reads the selected Hytale account's access token, or null when no Hytale account
    /// is selected. A token failure is left to the caller, which falls back to the device flow.</summary>
    public async Task<string?> SelectedAccessTokenAsync(CancellationToken ct = default)
    {
        var account = await SelectedAsync(ct).ConfigureAwait(false);
        return account is null
            ? null
            : await ReadAccessTokenAsync(account, ct).ConfigureAwait(false);
    }

    private bool SupportsGameSession(Account account) =>
        _sessions is not null && _sessions.Supports(account, Capability);
}
