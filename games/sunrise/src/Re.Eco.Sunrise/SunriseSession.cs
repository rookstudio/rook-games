namespace Re.Eco.Sunrise;

/// <summary>One official Java session for the game's read-once session file. The access token is
/// a Minecraft Services token; it exists only until the file is written.</summary>
public sealed record SunriseSession(
    string Name,
    string Uuid,
    string AccessToken,
    string UserType,
    string? Xuid = null);

/// <summary>The selected shared account a session source would act on, without credentials.</summary>
public sealed record SunriseSharedAccount(string Id, string Username);

/// <summary>A platform-owned official Java session source. Direct Play uses it when the selected
/// account can supply a session; otherwise it can run an offline profile.</summary>
public interface ISunriseSessionSource
{
    /// <summary>The selected shared account this source would use, or null when it has none. A
    /// source that only supplies sessions inherits this default.</summary>
    Task<SunriseSharedAccount?> SelectedAccountAsync(CancellationToken ct) =>
        Task.FromResult<SunriseSharedAccount?>(null);

    /// <summary>Whether the selected platform account can produce an official Java session.</summary>
    Task<bool> CanProvideAsync(CancellationToken ct);

    /// <summary>Reads the selected account's current session, or null when it does not apply.</summary>
    Task<SunriseSession?> GetAsync(CancellationToken ct);
}
