namespace Re.Eco.Sunrise;

/// <summary>One Microsoft session for the game's read-once session file. The access token is a
/// Minecraft Services token; it exists only until the file is written.</summary>
public sealed record SunriseSession(
    string Name,
    string Uuid,
    string AccessToken,
    string? Xuid = null);

/// <summary>A platform-owned Microsoft session source. Direct Play uses it when the selected
/// account can supply a session; otherwise it can run an offline profile.</summary>
public interface ISunriseSessionSource
{
    /// <summary>Whether the selected platform account can produce a Microsoft session.</summary>
    Task<bool> CanProvideAsync(CancellationToken ct);

    /// <summary>Reads the selected account's current session, or null when it does not apply.</summary>
    Task<SunriseSession?> GetAsync(CancellationToken ct);
}
