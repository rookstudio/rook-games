using Re.Abi;

namespace Re.Eco.Honkai;

/// <summary>The durable settings Honkai commands persist. Every field is an explicit override; an
/// absent field means "discover", never a guessed path.</summary>
public sealed record HonkaiSettingsDocument(
    string? GameDirectory = null,
    string? LatestVersionOverride = null);

/// <summary>One stored setting value. Each setting is its own store entity, so writing one never
/// rewrites the other and a crash cannot leave them disagreeing.</summary>
public sealed record HonkaiSettingValue(string Value);

/// <summary>Persists the explicit install root and the latest-version override through the
/// launcher's journaled store. Two entities, one atomic write each: no file in the game directory
/// is ever created or changed by a setting.</summary>
public sealed class HonkaiSettingsStore(IStore store)
{
    /// <summary>The stable kind both setting entities live under.</summary>
    public const string StoreKind = "honkai.settings";

    private static readonly EntityRef GameDirectoryEntity = new(StoreKind, "game-directory");
    private static readonly EntityRef LatestVersionEntity = new(StoreKind, "latest-version");

    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Reads both settings; a missing or mistyped entity is simply absent.</summary>
    public async Task<HonkaiSettingsDocument> ReadAsync(CancellationToken ct = default)
    {
        var directory = await ReadValueAsync(GameDirectoryEntity, ct).ConfigureAwait(false);
        var latest = await ReadValueAsync(LatestVersionEntity, ct).ConfigureAwait(false);
        return new HonkaiSettingsDocument(directory, latest);
    }

    /// <summary>Stores the explicit root, or clears it with null/blank.</summary>
    public Task SetGameDirectoryAsync(string? path, CancellationToken ct = default) =>
        WriteAsync(GameDirectoryEntity, path, ct);

    /// <summary>Stores the latest-version override, or clears it with null/blank.</summary>
    public Task SetLatestVersionOverrideAsync(string? version, CancellationToken ct = default) =>
        WriteAsync(LatestVersionEntity, version, ct);

    private async Task<string?> ReadValueAsync(EntityRef entity, CancellationToken ct)
    {
        var value = await _store.GetAsync<HonkaiSettingValue>(entity, ct).ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(value?.Value) ? null : value!.Value.Trim();
    }

    private async Task WriteAsync(EntityRef entity, string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            await _store.DeleteAsync<HonkaiSettingValue>(entity, ct).ConfigureAwait(false);
            return;
        }

        await _store.SetAsync(entity, new HonkaiSettingValue(value.Trim()), ct)
            .ConfigureAwait(false);
    }
}
