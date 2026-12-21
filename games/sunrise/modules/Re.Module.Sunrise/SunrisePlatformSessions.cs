using Re.Accounts;
using Re.Eco.Sunrise;

namespace Re.Module.Sunrise;

/// <summary>Projects a selected online account into the session shape Sunrise accepts. The account
/// module owns authentication and refresh; this adapter requests the official Java session
/// capability's provider-neutral material contract and maps its values into a read-once session.
/// The lease is disposed before returning because the session record keeps only plain strings.</summary>
internal sealed class SunrisePlatformSessions(
    IAccountDirectory accounts,
    IAccountSessionBroker sessions,
    IAccountSessionFileProjection? sessionFiles = null) : ISunriseSessionSource
{
    private static readonly AccountSessionFileRequest SessionFileRequest = new(
        SunriseAccountSelection.Capability,
        [
            new AccountSessionFileField("username", "name", Kind: AccountSessionFieldKind.Text),
            new AccountSessionFileField("uuid", "uuid", Kind: AccountSessionFieldKind.Uuid),
            new AccountSessionFileField("user-type", "user_type", Kind: AccountSessionFieldKind.SafeToken),
            new AccountSessionFileField("access-token", "access_token", Kind: AccountSessionFieldKind.Text),
            new AccountSessionFileField("xuid", "xuid", Required: false, Kind: AccountSessionFieldKind.Text),
        ]);

    private static readonly string[] RequiredNames =
        ["username", "uuid", "user-type", "access-token"];

    private static readonly string[] AllowedNames =
        ["username", "uuid", "user-type", "access-token", "xuid"];

    public async Task<SunriseSharedAccount?> SelectedAccountAsync(CancellationToken ct)
    {
        var account = await SunriseAccountSelection.SelectedAsync(accounts, sessions, ct).ConfigureAwait(false);
        return account is null || account.IsOffline
            ? null
            : new SunriseSharedAccount(account.Id, account.Username);
    }

    public async Task<bool> CanProvideAsync(CancellationToken ct) =>
        SunriseAccountSelection.Capable(
            await SunriseAccountSelection.SelectedAsync(accounts, sessions, ct).ConfigureAwait(false),
            sessions);

    public async Task<SunriseSessionFileReservation?> ReserveSessionFileAsync(CancellationToken ct)
    {
        if (sessionFiles is null)
            return null;
        var account = await SunriseAccountSelection.SelectedAsync(accounts, sessions, ct)
            .ConfigureAwait(false);
        if (account is null || account.IsOffline)
            return null;
        var reservation = await sessionFiles
            .ReserveAsync(account, SessionFileRequest, ct)
            .ConfigureAwait(false);
        return new SunriseSessionFileReservation(reservation.Path);
    }

    public async Task<ISunriseSessionFileLease?> MaterializeSessionFileAsync(
        string path,
        CancellationToken ct)
    {
        if (sessionFiles is null)
            return null;
        var account = await SunriseAccountSelection.SelectedAsync(accounts, sessions, ct)
            .ConfigureAwait(false);
        if (account is null || account.IsOffline)
        {
            throw Incomplete(
                "No selected online account can provide a Sunrise launch session file.");
        }
        var lease = await sessionFiles
            .MaterializeAsync(account, new AccountSessionFileReservation(path), ct)
            .ConfigureAwait(false);
        if (!string.Equals(lease.Path, path, StringComparison.Ordinal))
        {
            await lease.DisposeAsync().ConfigureAwait(false);
            throw Incomplete("The materialized session file path does not match the approved path.");
        }
        return new MaterializedSessionFile(lease);
    }

    public async Task<SunriseSession?> GetAsync(CancellationToken ct)
    {
        var account = await SunriseAccountSelection.SelectedAsync(accounts, sessions, ct).ConfigureAwait(false);
        if (account is null || account.IsOffline)
            return null;

        try
        {
            var lease = await sessions.AcquireMaterialAsync(
                    account, SunriseAccountSelection.Capability, ct: ct)
                .ConfigureAwait(false);
            try
            {
                var materials = new Dictionary<string, AccountSecretMaterial>(StringComparer.Ordinal);
                foreach (var material in lease.Materials)
                {
                    if (material is null
                        || !AllowedNames.Contains(material.Name, StringComparer.Ordinal))
                    {
                        throw Incomplete(
                            $"Sunrise session returned unknown material '{material?.Name}'.");
                    }
                    if (!materials.TryAdd(material.Name, material))
                    {
                        throw Incomplete(
                            $"Sunrise session returned duplicate material '{material.Name}'.");
                    }
                }
                foreach (var name in RequiredNames)
                {
                    if (!materials.ContainsKey(name))
                        throw Incomplete($"Sunrise session is missing material '{name}'.");
                }

                var username = await ReadAsync(materials["username"], ct).ConfigureAwait(false);
                var uuid = await ReadAsync(materials["uuid"], ct).ConfigureAwait(false);
                var userType = await ReadAsync(materials["user-type"], ct).ConfigureAwait(false);
                var accessToken = await ReadAsync(materials["access-token"], ct)
                    .ConfigureAwait(false);
                if (!Guid.TryParse(uuid, out _))
                {
                    throw Incomplete(
                        $"Sunrise session material 'uuid' is not a UUID: '{uuid}'.");
                }
                if (!IsSafeUserType(userType))
                {
                    throw Incomplete(
                        "Sunrise session material 'user-type' is not a safe token.");
                }
                string? xuid = null;
                if (materials.TryGetValue("xuid", out var xuidMaterial))
                {
                    xuid = await ReadAsync(xuidMaterial, ct).ConfigureAwait(false);
                }
                return new SunriseSession(username, uuid, accessToken, userType, xuid);
            }
            finally
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (AccountProviderException exception)
        {
            throw new InvalidOperationException(
                "The selected account cannot be used for online Sunrise: " + exception.Message);
        }
    }

    private static Task<string> ReadAsync(AccountSecretMaterial material, CancellationToken ct) =>
        material.Source.UseAsync(
            material.Reference,
            value => string.IsNullOrWhiteSpace(value)
                ? throw Incomplete($"Sunrise session material '{material.Name}' is blank.")
                : Task.FromResult(value),
            ct);

    private static bool IsSafeUserType(string value) =>
        value.Length > 0
        && value.All(character =>
            character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z')
                or (>= '0' and <= '9') or '_' or '.' or '-');

    private static AccountProviderException Incomplete(string message) =>
        new("session-incomplete", message);

    private sealed class MaterializedSessionFile(AccountSessionFileLease lease)
        : ISunriseSessionFileLease
    {
        public string Path => lease.Path;

        public ValueTask DisposeAsync() => lease.DisposeAsync();
    }
}

/// <summary>The one account selection Sunrise acts on: an explicit Sunrise selection wins;
/// otherwise the first capable selection among the shared Minecraft and launcher-wide bindings, so
/// a person who signed in once for Minecraft does not have to select the same account twice.</summary>
internal static class SunriseAccountSelection
{
    internal const string Capability = "minecraft:java-session";

    internal static async Task<Account?> SelectedAsync(
        IAccountDirectory accounts,
        IAccountSessionBroker sessions,
        CancellationToken ct)
    {
        var explicitSelection = await accounts.GetSelectedAsync("sunrise", ct)
            .ConfigureAwait(false);
        if (explicitSelection is not null)
            return explicitSelection;

        var capable = await sessions.GetSelectedForCapabilityAsync(Capability, "sunrise", ct)
            .ConfigureAwait(false);
        if (Capable(capable, sessions))
            return capable;

        var minecraft = await accounts.GetSelectedAsync("minecraft", ct).ConfigureAwait(false);
        var fallback = await accounts.GetSelectedAsync("default", ct).ConfigureAwait(false);
        return Capable(minecraft, sessions) ? minecraft
            : Capable(fallback, sessions) ? fallback
            : minecraft ?? fallback;
    }

    internal static bool Capable(Account? account, IAccountSessionBroker sessions) =>
        account is { IsOffline: false } && sessions.Supports(account, Capability);
}
