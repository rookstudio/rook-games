using Re.Accounts;
using Re.Application.Launching;
using Re.Eco.Minecraft;

namespace Re.Module.Minecraft;

/// <summary>One provider-derived Minecraft game session for an online launch. The values come from
/// the account broker's operation-scoped material lease; the launch consumes only the provider's
/// access-token material and never reads the secret itself. Disposing releases every leased
/// value.</summary>
internal sealed class MinecraftSession : IAsyncDisposable
{
    private static readonly string[] RequiredNames =
        ["username", "uuid", "user-type", "access-token"];

    private readonly AccountSessionLease _lease;

    private MinecraftSession(
        AccountSessionLease lease,
        string username,
        string uuid,
        string userType,
        LaunchSecretMaterial accessToken)
    {
        _lease = lease;
        Username = username;
        Uuid = uuid;
        UserType = userType;
        AccessToken = accessToken;
    }

    /// <summary>The provider-supplied Minecraft profile name.</summary>
    public string Username { get; }

    /// <summary>The provider-supplied Minecraft profile UUID, as returned by the provider.</summary>
    public string Uuid { get; }

    /// <summary>The provider-supplied opaque <c>--userType</c> token.</summary>
    public string UserType { get; }

    /// <summary>The generic launch identity the launch pipeline decodes.</summary>
    public string LaunchIdentity => MinecraftLaunch.SessionIdentity(Username, Uuid, UserType);

    /// <summary>The provider-owned access token projected to the launch placeholder.</summary>
    public LaunchSecretMaterial AccessToken { get; }

    /// <summary>Acquires the <c>minecraft:game-session</c> material for an account and validates
    /// the exact provider-supplied value names. Unknown, duplicate, missing or blank values refuse
    /// the session as incomplete.</summary>
    public static async Task<MinecraftSession> AcquireAsync(
        IAccountSessionBroker accountSessions,
        Account account,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accountSessions);
        ArgumentNullException.ThrowIfNull(account);
        var lease = await accountSessions
            .AcquireMaterialAsync(account, MinecraftLaunch.SessionCapability, ct: ct)
            .ConfigureAwait(false);
        try
        {
            var materials = new Dictionary<string, AccountSecretMaterial>(
                StringComparer.Ordinal);
            foreach (var material in lease.Materials)
            {
                if (material is null
                    || !RequiredNames.Contains(material.Name, StringComparer.Ordinal))
                {
                    throw Incomplete(
                        $"Minecraft session returned unknown material '{material?.Name}'.");
                }
                if (!materials.TryAdd(material.Name, material))
                {
                    throw Incomplete(
                        $"Minecraft session returned duplicate material '{material.Name}'.");
                }
            }
            foreach (var name in RequiredNames)
            {
                if (!materials.ContainsKey(name))
                    throw Incomplete($"Minecraft session is missing material '{name}'.");
            }

            var username = await ReadAsync(materials["username"], ct).ConfigureAwait(false);
            var uuid = await ReadAsync(materials["uuid"], ct).ConfigureAwait(false);
            var userType = await ReadAsync(materials["user-type"], ct).ConfigureAwait(false);
            if (!Guid.TryParse(uuid, out _))
            {
                throw Incomplete(
                    $"Minecraft session material 'uuid' is not a UUID: '{uuid}'.");
            }
            try
            {
                MinecraftLaunch.ValidateSessionUserType(userType);
            }
            catch (InvalidOperationException exception)
            {
                throw Incomplete(exception.Message);
            }

            var token = materials["access-token"];
            if (string.IsNullOrWhiteSpace(token.Reference.Value))
                throw Incomplete("Minecraft session material 'access-token' is blank.");
            var accessToken = new LaunchSecretMaterial(
                token.Provider,
                token.Source,
                token.Reference,
                MinecraftLaunch.AccessToken,
                lease.ExpiresUtc ?? token.ExpiryUtc);
            return new MinecraftSession(lease, username, uuid, userType, accessToken);
        }
        catch
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static Task<string> ReadAsync(AccountSecretMaterial material, CancellationToken ct) =>
        material.Source.UseAsync(
            material.Reference,
            value => string.IsNullOrWhiteSpace(value)
                ? throw Incomplete($"Minecraft session material '{material.Name}' is blank.")
                : Task.FromResult(value),
            ct);

    private static AccountProviderException Incomplete(string message) =>
        new("session-incomplete", message);

    public ValueTask DisposeAsync() => _lease.DisposeAsync();
}
