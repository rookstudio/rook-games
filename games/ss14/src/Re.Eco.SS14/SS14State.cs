using System.Text.Json;
using Re.Abi;

namespace Re.Eco.SS14;

/// <summary>One favorite server, stored by canonical address so re-adding a default-port variant
/// cannot create a duplicate.</summary>
public sealed record SS14Favorite
{
    /// <summary>The canonical address text.</summary>
    public required string Address { get; init; }

    /// <summary>The last known display name.</summary>
    public string? Name { get; init; }

    /// <summary>When the favorite was added.</summary>
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>One connection history row, bounded by the module so the store cannot grow without
/// limit.</summary>
public sealed record SS14HistoryEntry
{
    /// <summary>The canonical address text.</summary>
    public required string Address { get; init; }

    /// <summary>The last known display name.</summary>
    public string? Name { get; init; }

    /// <summary>The last connection time.</summary>
    public DateTimeOffset LastConnectedAt { get; init; }

    /// <summary>How many successful connections the module recorded.</summary>
    public int Connections { get; init; } = 1;
}

/// <summary>The module's durable document. Account selection is deliberately absent: the shared
/// account directory owns it, and duplicating it here would create two answers to one question.</summary>
public sealed record SS14StateDocument
{
    /// <summary>The current schema.</summary>
    public const int CurrentSchema = 1;

    /// <summary>The stored schema version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchema;

    /// <summary>User-added hubs. The official hub is configuration, not stored state.</summary>
    public IReadOnlyList<SS14Hub> Hubs { get; init; } = [];

    /// <summary>Favorite servers.</summary>
    public IReadOnlyList<SS14Favorite> Favorites { get; init; } = [];

    /// <summary>Most recent connections, newest first.</summary>
    public IReadOnlyList<SS14HistoryEntry> History { get; init; } = [];

    /// <summary>Accepted privacy policies by identifier; the value is the accepted version.</summary>
    public IReadOnlyDictionary<string, string> AcceptedPolicies { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The address selected by the last successful connect or the last explicit pick.</summary>
    public string? LastServerAddress { get; init; }

    /// <summary>User arguments appended to every launch.</summary>
    public string? ExtraArguments { get; init; }
}

/// <summary>Atomic read/write access to the SS14 durable document. Every mutation is one
/// read-modify-write transaction, so two launcher processes cannot lose favorites, history or a
/// policy acceptance.</summary>
public sealed class SS14State
{
    /// <summary>The stable store kind.</summary>
    public const string StoreKind = "ss14.state";
    /// <summary>The maximum retained history rows.</summary>
    public const int HistoryLimit = 100;

    private static readonly EntityRef StateEntity = new(StoreKind, "root");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private IStore _store;
    private IStoreAtomic? _atomic;

    /// <summary>Creates state over the launcher store and the module root. The store is validated
    /// lazily because a module registers before the host activates its plugins: the host's
    /// activation store is the migration-aware wrapper, not necessarily the raw registration
    /// store. <see cref="Bind"/> replaces it at activation time.</summary>
    public SS14State(IStore store, string root)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Root = Path.GetFullPath(root);
    }

    /// <summary>Binds the store the host activated this module over. Registration-time state must
    /// resolve through this after activation rather than keep the raw registration store, which
    /// may not be the store the host exposes.</summary>
    internal void Bind(IStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _atomic = store as IStoreAtomic
            ?? throw new InvalidOperationException(
                "SS14 state needs the launcher's atomic store (IStoreAtomic).");
        _store = store;
    }

    private IStoreAtomic Atomic => _atomic
        ??= _store as IStoreAtomic
            ?? throw new InvalidOperationException(
                "SS14 state needs the launcher's atomic store (IStoreAtomic).");

    /// <summary>The module data root.</summary>
    public string Root { get; }

    /// <summary>Reads the current document, or the empty schema on first use.</summary>
    public async Task<SS14StateDocument> ReadAsync(CancellationToken ct = default)
    {
        var document = await _store.GetAsync<SS14StateDocument>(StateEntity, ct).ConfigureAwait(false)
            ?? new SS14StateDocument();
        if (document.SchemaVersion != SS14StateDocument.CurrentSchema)
        {
            throw new SS14Exception(
                "ss14.state-unsupported",
                $"SS14 state uses schema {document.SchemaVersion}; this module understands "
                + $"schema {SS14StateDocument.CurrentSchema}.");
        }
        return Normalize(document);
    }

    /// <summary>Adds or updates one favorite.</summary>
    public async Task<SS14Favorite> AddFavoriteAsync(
        string address, string? name, CancellationToken ct = default)
    {
        var canonical = SS14Uris.Parse(address).Value;
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var existing = read.Favorites.FirstOrDefault(item => Same(item.Address, canonical));
        var favorite = new SS14Favorite
        {
            Address = canonical,
            Name = string.IsNullOrWhiteSpace(name) ? existing?.Name : name.Trim(),
            AddedAt = existing?.AddedAt ?? DateTimeOffset.UtcNow,
        };
        await MutateAsync(document =>
        {
            var others = document.Favorites
                .Where(item => !Same(item.Address, canonical))
                .ToArray();
            return document with { Favorites = [favorite, .. others] };
        }, read, ct).ConfigureAwait(false);
        return favorite;
    }

    /// <summary>Removes one favorite by canonical address.</summary>
    public async Task<bool> RemoveFavoriteAsync(string address, CancellationToken ct = default)
    {
        var canonical = SS14Uris.Parse(address).Value;
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var exists = read.Favorites.Any(item => Same(item.Address, canonical));
        if (!exists)
            return false;
        await MutateAsync(document => document with
        {
            Favorites = document.Favorites
                .Where(item => !Same(item.Address, canonical))
                .ToArray(),
        }, read, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Adds or updates one user hub.</summary>
    public async Task<SS14Hub> AddHubAsync(string name, string url, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalized = NormalizeHubUrl(url);
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var id = UniqueId(Slug(name), candidate => read.Hubs.Any(hub => Same(hub.Id, candidate)));
        var hub = new SS14Hub
        {
            Id = id,
            Name = name.Trim(),
            Url = normalized,
            Official = false,
        };
        await MutateAsync(document => document with
        {
            Hubs = [.. document.Hubs.Where(existing => !Same(existing.Url, normalized)), hub],
        }, read, ct).ConfigureAwait(false);
        return hub;
    }

    /// <summary>Removes one user hub by id, name or URL. The built-in official hub is configuration
    /// and cannot be removed from stored state.</summary>
    public async Task<bool> RemoveHubAsync(string reference, CancellationToken ct = default)
    {
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var hub = read.Hubs.FirstOrDefault(item =>
            Same(item.Id, reference) || Same(item.Name, reference) || Same(item.Url, reference));
        if (hub is null)
            return false;
        await MutateAsync(document => document with
        {
            Hubs = document.Hubs
                .Where(item => !Same(item.Id, hub.Id))
                .ToArray(),
        }, read, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Records one successful connection and selects the address.</summary>
    public async Task RecordConnectionAsync(
        string address, string? name, CancellationToken ct = default)
    {
        var canonical = SS14Uris.Parse(address).Value;
        var read = await ReadAsync(ct).ConfigureAwait(false);
        await MutateAsync(document =>
        {
            var previous = document.History.FirstOrDefault(item => Same(item.Address, canonical));
            var entry = new SS14HistoryEntry
            {
                Address = canonical,
                Name = string.IsNullOrWhiteSpace(name) ? previous?.Name : name.Trim(),
                LastConnectedAt = DateTimeOffset.UtcNow,
                Connections = (previous?.Connections ?? 0) + 1,
            };
            var history = new[] { entry }
                .Concat(document.History.Where(item => !Same(item.Address, canonical)))
                .Take(HistoryLimit)
                .ToArray();
            return document with
            {
                History = history,
                LastServerAddress = canonical,
            };
        }, read, ct).ConfigureAwait(false);
    }

    /// <summary>Selects one address without inventing a connection.</summary>
    public async Task SelectServerAsync(string address, CancellationToken ct = default)
    {
        var canonical = SS14Uris.Parse(address).Value;
        var read = await ReadAsync(ct).ConfigureAwait(false);
        await MutateAsync(
            document => document with { LastServerAddress = canonical },
            read,
            ct).ConfigureAwait(false);
    }

    /// <summary>Clears all history while leaving favorites intact.</summary>
    public async Task<int> ClearHistoryAsync(CancellationToken ct = default)
    {
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var count = read.History.Count;
        await MutateAsync(document => document with { History = [] }, read, ct)
            .ConfigureAwait(false);
        return count;
    }

    /// <summary>Records acceptance of one privacy-policy version.</summary>
    public async Task AcceptPolicyAsync(
        SS14PrivacyPolicy policy, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var read = await ReadAsync(ct).ConfigureAwait(false);
        var accepted = new Dictionary<string, string>(read.AcceptedPolicies, StringComparer.Ordinal)
        {
            [policy.Identifier] = policy.Version,
        };
        await MutateAsync(
            document => document with { AcceptedPolicies = accepted },
            read,
            ct).ConfigureAwait(false);
    }

    /// <summary>Whether the exact policy version was accepted.</summary>
    public static bool HasAccepted(SS14StateDocument document, SS14PrivacyPolicy? policy) =>
        policy is null
        || (document.AcceptedPolicies.TryGetValue(policy.Identifier, out var version)
            && string.Equals(version, policy.Version, StringComparison.Ordinal));

    /// <summary>Replaces favorites and user hubs in one transaction, preserving any local
    /// official hubs. Used by a shared profile import; malformed rows must be filtered by the
    /// caller before this point.</summary>
    public async Task ReplaceServerProfileAsync(
        IReadOnlyList<SS14Favorite> favorites,
        IReadOnlyList<SS14Hub> hubs,
        CancellationToken ct = default)
    {
        var read = await ReadAsync(ct).ConfigureAwait(false);
        await MutateAsync(
            document => document with
            {
                Favorites = [.. favorites],
                Hubs =
                [
                    .. document.Hubs.Where(hub => hub.Official),
                    .. hubs.Where(hub => !hub.Official),
                ],
            },
            read,
            ct).ConfigureAwait(false);
    }

    /// <summary>Replaces the extra launch arguments.</summary>
    public async Task SetExtraArgumentsAsync(string? arguments, CancellationToken ct = default)
    {
        var cleaned = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim();
        var read = await ReadAsync(ct).ConfigureAwait(false);
        await MutateAsync(
            document => document with { ExtraArguments = cleaned },
            read,
            ct).ConfigureAwait(false);
    }

    private async Task MutateAsync(
        Func<SS14StateDocument, SS14StateDocument> mutate,
        SS14StateDocument read,
        CancellationToken ct)
    {
        await Atomic.TryAddAsync(StateEntity, read, ct).ConfigureAwait(false);
        var write = await Atomic.UpdateAsync(StateEntity, mutate, ct).ConfigureAwait(false);
        if (!write.Written)
        {
            throw new SS14Exception(
                "ss14.state-write-failed",
                "SS14 state could not be updated in the launcher store.");
        }
    }

    private static SS14StateDocument Normalize(SS14StateDocument document) => document with
    {
        Hubs = document.Hubs ?? [],
        Favorites = document.Favorites ?? [],
        History = (document.History ?? []).Take(HistoryLimit).ToArray(),
        AcceptedPolicies = document.AcceptedPolicies
            ?? new Dictionary<string, string>(StringComparer.Ordinal),
    };

    private static string NormalizeHubUrl(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new SS14Exception(
                "ss14.hub-invalid",
                $"'{url}' is not an http(s) hub URL.");
        }
        var builder = new UriBuilder(uri) { Query = string.Empty, Fragment = string.Empty };
        if (!builder.Path.EndsWith('/'))
            builder.Path += "/";
        return builder.Uri.ToString();
    }

    private static string Slug(string value)
    {
        var clean = new string(
            value.Trim().ToLowerInvariant()
                .Select(character => char.IsLetterOrDigit(character) ? character : '-')
                .ToArray());
        while (clean.Contains("--", StringComparison.Ordinal))
            clean = clean.Replace("--", "-", StringComparison.Ordinal);
        clean = clean.Trim('-');
        return clean.Length == 0 ? "hub" : clean;
    }

    private static string UniqueId(string seed, Func<string, bool> exists)
    {
        if (!exists(seed))
            return seed;
        for (var index = 2; ; index++)
        {
            var candidate = $"{seed}-{index}";
            if (!exists(candidate))
                return candidate;
        }
    }

    private static bool Same(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
