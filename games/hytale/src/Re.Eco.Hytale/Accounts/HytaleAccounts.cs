using Re.Accounts;

namespace Re.Eco.Hytale;

/// <summary>The Hytale consumer over the account directory and session broker. It never stores a
/// credential itself: the broker refreshes and selects one capable account, and the host-owned
/// account launch workflow derives the short-lived game-session material at launch.</summary>
public sealed class HytaleAccounts
{
    /// <summary>The consumer binding Hytale owns in the account directory.</summary>
    public const string ConsumerId = "hytale";

    /// <summary>The provider id the Hytale package's account-provider component registers.</summary>
    public const string ProviderId = "hytale";

    /// <summary>The capability a Hytale game session needs.</summary>
    public const string Capability = "hytale:game-session";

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
    /// that capability is never used for a Hytale session. The broker's capability-selection path
    /// runs first so the host records the guest-authorized account before any launch binding.</summary>
    public async Task<Account?> SelectedAsync(CancellationToken ct = default)
    {
        if (_directory is null || _sessions is null)
            return null;

        var capable = await _sessions
            .GetSelectedForCapabilityAsync(Capability, ConsumerId, ct)
            .ConfigureAwait(false);
        if (capable is not null)
            return capable;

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

    private bool SupportsGameSession(Account account) =>
        _sessions is not null && _sessions.Supports(account, Capability);
}
