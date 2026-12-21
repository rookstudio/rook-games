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

/// <summary>A read-once session file path reserved by the host. The path carries no secret; the
/// host writes the materialized document only when the launch starts.</summary>
public sealed record SunriseSessionFileReservation(string Path);

/// <summary>One materialized read-once session file. Disposing it removes the file from the host.</summary>
public interface ISunriseSessionFileLease : IAsyncDisposable
{
    /// <summary>The absolute path passed to the approved process.</summary>
    string Path { get; }
}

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

    /// <summary>Reserves a host-owned read-once file path for the next online launch. A source
    /// that cannot materialize host-owned files returns null and uses <see cref="GetAsync"/>.</summary>
    Task<SunriseSessionFileReservation?> ReserveSessionFileAsync(CancellationToken ct) =>
        Task.FromResult<SunriseSessionFileReservation?>(null);

    /// <summary>Materializes the host-owned session file at the approved path. Returning null
    /// directs the launch to use <see cref="GetAsync"/> and write the file locally.</summary>
    Task<ISunriseSessionFileLease?> MaterializeSessionFileAsync(
        string path,
        CancellationToken ct) =>
        Task.FromResult<ISunriseSessionFileLease?>(null);
}
