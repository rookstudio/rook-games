using Re.Accounts;

namespace Re.Eco.SS14;

/// <summary>The SS14 account provider. Credentials always come from the account surface's
/// provider-neutral prompt: this provider never reads a process-wide environment variable or keeps
/// a token in memory after the login result is projected.</summary>
public sealed class SS14AccountProvider(SS14AuthClient auth) : IAccountProvider
{
    /// <inheritdoc />
    public string Id => SS14AuthClient.ProviderId;

    /// <inheritdoc />
    public string DisplayName => "Space Station 14";

    /// <inheritdoc />
    public IReadOnlyCollection<string> Capabilities => [SS14AuthClient.Capability];

    /// <inheritdoc />
    public async Task<AccountLoginResult> LoginAsync(
        AccountLoginRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            throw new AccountProviderException(
                "invalid-name", "--name is only valid for offline accounts.");
        }
        if (request.AskCredentials is null)
        {
            throw new AccountProviderException(
                "interactive-login-required",
                "SS14 sign-in needs an interactive credential prompt. Run: rl account login ss14");
        }
        var credentials = await request.AskCredentials(
            new AccountCredentialRequest(
                Id,
                DefaultUsername: null,
                RequiresUsername: true,
                RequiresPassword: true,
                RequiresTotp: false,
                Message: "SS14 account credentials"),
            ct).ConfigureAwait(false);
        if (credentials is null || string.IsNullOrWhiteSpace(credentials.Username)
            || string.IsNullOrEmpty(credentials.Password))
        {
            throw new AccountProviderException(
                "login-cancelled", "SS14 sign-in was cancelled or received no credentials.");
        }
        try
        {
            try
            {
                var session = await auth.AuthenticateAsync(
                    credentials.Username,
                    credentials.Password,
                    credentials.Totp,
                    ct).ConfigureAwait(false);
                return ToResult(session);
            }
            catch (SS14Exception exception) when (
                exception.Code == "ss14.auth-tfa-required" && request.AskSecret is not null)
            {
                var code = await request.AskSecret(
                    "SS14 two-factor code",
                    "The account requires a current authenticator code.",
                    ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(code))
                {
                    throw new AccountProviderException(
                        "login-cancelled", "SS14 two-factor authentication was cancelled.", exception);
                }
                var session = await auth.AuthenticateAsync(
                    credentials.Username,
                    credentials.Password,
                    code,
                    ct).ConfigureAwait(false);
                return ToResult(session);
            }
        }
        catch (SS14Exception exception)
        {
            throw new AccountProviderException(exception.Code, exception.Message, exception);
        }
    }

    /// <inheritdoc />
    public async Task<AccountLoginResult> RefreshAsync(
        Account account,
        AccountCredential current,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(current);
        try
        {
            var session = await auth.RefreshAsync(
                current.AccessToken,
                account.Username,
                account.ProfileId,
                ct).ConfigureAwait(false);
            return ToResult(session);
        }
        catch (SS14Exception exception)
        {
            throw new AccountProviderException(exception.Code, exception.Message, exception);
        }
    }

    /// <summary>Projects a session into the provider-neutral account draft and secret bundle.</summary>
    public static AccountLoginResult ToResult(SS14AuthSession session) => new(
        new AccountDraft(
            session.UserId,
            session.Username,
            session.UserId,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ss14:user-id"] = session.UserId,
                ["ss14:name"] = session.Username,
            },
            session.ExpireTime),
        new AccountCredential
        {
            AccessToken = session.Token,
        });
}
