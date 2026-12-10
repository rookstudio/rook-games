using Re.Abi;

namespace Re.Eco.HoYo;

/// <summary>The durable settings a HoYo command persists. Every field is an explicit override; an
/// absent field means "discover", never a guessed path.</summary>
public sealed record HoYoSettingsDocument(
    string? GameDirectory = null,
    string? LatestVersionOverride = null);

/// <summary>One stored setting value. Each setting is its own store entity, so writing one never
/// rewrites the other and a crash cannot leave them disagreeing.</summary>
public sealed record HoYoSettingValue(string Value);

/// <summary>Persists the explicit install root and the latest-version override for one game through
/// the launcher's journaled store. Two entities, one atomic write each: no file in the game
/// directory is ever created or changed by a setting.</summary>
public sealed class HoYoSettingsStore(IStore store, HoYoGameDescriptor game)
{
    private readonly EntityRef _gameDirectoryEntity =
        new(StoreKindFor(game), "game-directory");
    private readonly EntityRef _latestVersionEntity =
        new(StoreKindFor(game), "latest-version");
    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>The stable kind both setting entities live under.</summary>
    public string StoreKind => StoreKindFor(game);

    /// <summary>Reads both settings; a missing or mistyped entity is simply absent.</summary>
    public async Task<HoYoSettingsDocument> ReadAsync(CancellationToken ct = default)
    {
        var directory = await ReadValueAsync(_gameDirectoryEntity, ct).ConfigureAwait(false);
        var latest = await ReadValueAsync(_latestVersionEntity, ct).ConfigureAwait(false);
        return new HoYoSettingsDocument(directory, latest);
    }

    /// <summary>Stores the explicit root, or clears it with null/blank.</summary>
    public Task SetGameDirectoryAsync(string? path, CancellationToken ct = default) =>
        WriteAsync(_gameDirectoryEntity, path, ct);

    /// <summary>Stores the latest-version override, or clears it with null/blank.</summary>
    public Task SetLatestVersionOverrideAsync(string? version, CancellationToken ct = default) =>
        WriteAsync(_latestVersionEntity, version, ct);

    private static string StoreKindFor(HoYoGameDescriptor game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return $"{game.SettingsNamespace}.settings";
    }

    private async Task<string?> ReadValueAsync(EntityRef entity, CancellationToken ct)
    {
        var value = await _store.GetAsync<HoYoSettingValue>(entity, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(value?.Value) ? null : value!.Value.Trim();
    }

    private async Task WriteAsync(EntityRef entity, string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            await _store.DeleteAsync<HoYoSettingValue>(entity, ct).ConfigureAwait(false);
            return;
        }

        await _store.SetAsync(entity, new HoYoSettingValue(value.Trim()), ct)
            .ConfigureAwait(false);
    }
}
