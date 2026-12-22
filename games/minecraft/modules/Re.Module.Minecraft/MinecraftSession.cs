using Re.Accounts;
using Re.Application.Launching;
using Re.Eco.Minecraft;

namespace Re.Module.Minecraft;

/// <summary>One provider-derived Minecraft session profile for an online launch. Only the
/// provider's explicitly non-secret visible facts (username, uuid, user-type) are ever held here;
/// the access token is mapped to <see cref="MinecraftLaunch.AccessToken"/> and injected by the
/// host at the process boundary. Nothing in this type can read or expose the token value.</summary>
internal sealed class MinecraftSession
{
    private const string DefaultUserType = "msa";
    private static readonly string[] VisibleNames = ["username", "uuid", "user-type"];

    private MinecraftSession(string username, string uuid, string userType)
    {
        Username = username;
        Uuid = uuid;
        UserType = userType;
    }

    /// <summary>The provider-supplied Minecraft profile name.</summary>
    public string Username { get; }

    /// <summary>The provider-supplied Minecraft profile UUID, as returned by the provider.</summary>
    public string Uuid { get; }

    /// <summary>The provider-supplied opaque <c>--userType</c> token.</summary>
    public string UserType { get; }

    /// <summary>The generic launch identity the launch pipeline decodes.</summary>
    public string LaunchIdentity => MinecraftLaunch.SessionIdentity(Username, Uuid, UserType);

    /// <summary>The mapping from provider secret material names to the launch placeholder the
    /// ecosystem expects. Only the access token is secret; profile facts are visible values.</summary>
    internal static AccountLaunchMaterialRequest MaterialRequest(Account account) =>
        new(
            account.Id,
            MinecraftLaunch.SessionCapability,
            Placeholders: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["access-token"] = MinecraftLaunch.AccessToken,
            });

    /// <summary>Builds a syntactically valid provisional identity from account metadata for the
    /// host-bound launch probe that returns the provider's visible facts. The probe never starts a
    /// process; its result is discarded and the real launch uses the provider's visible facts.</summary>
    internal static string ProvisionalLaunchIdentity(Account account)
    {
        var uuid = account.Profiles?.GetValueOrDefault("minecraft:java") ?? account.ProfileId;
        if (string.IsNullOrWhiteSpace(uuid) || !Guid.TryParse(uuid, out _))
            uuid = Guid.Empty.ToString();
        var username = account.Username;
        if (username.Length is < 3 or > 16
            || username.Any(character => !IsAsciiLetterOrDigit(character) && character != '_'))
        {
            username = "Player";
        }
        return MinecraftLaunch.SessionIdentity(username, uuid, DefaultUserType);
    }

    /// <summary>Acquires only the provider's visible profile facts through the host-owned account
    /// launch workflow. The workflow maps the secret access token to the launch placeholder and
    /// disposes its lease before returning.</summary>
    internal static async Task<MinecraftSession> ResolveAsync(
        IAccountLaunchWorkflow workflow,
        Account account,
        ApplicationLaunchRequest probeRequest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(probeRequest);
        var result = await workflow
            .LaunchAsync(probeRequest, MaterialRequest(account), ct)
            .ConfigureAwait(false);
        return FromVisibleValues(result.VisibleValues);
    }

    internal static MinecraftSession FromVisibleValues(
        IReadOnlyDictionary<string, string> visibleValues)
    {
        ArgumentNullException.ThrowIfNull(visibleValues);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in visibleValues)
        {
            if (!VisibleNames.Contains(name, StringComparer.Ordinal))
                continue;
            if (string.IsNullOrWhiteSpace(value))
                throw Incomplete($"Minecraft session material '{name}' is blank.");
            values[name] = value;
        }
        foreach (var name in VisibleNames)
        {
            if (!values.ContainsKey(name))
                throw Incomplete($"Minecraft session is missing visible material '{name}'.");
        }

        var username = values["username"];
        var uuid = values["uuid"];
        var userType = values["user-type"];
        if (!Guid.TryParse(uuid, out _))
            throw Incomplete($"Minecraft session material 'uuid' is not a UUID: '{uuid}'.");
        try
        {
            MinecraftLaunch.ValidateSessionUserType(userType);
        }
        catch (InvalidOperationException exception)
        {
            throw Incomplete(exception.Message);
        }
        return new MinecraftSession(username, uuid, userType);
    }

    private static AccountProviderException Incomplete(string message) =>
        new("session-incomplete", message);

    private static bool IsAsciiLetterOrDigit(char character) =>
        character is >= 'A' and <= 'Z'
            or >= 'a' and <= 'z'
            or >= '0' and <= '9';
}
