using Re.Abi;

namespace Re.Eco.Hytale;

/// <summary>One user-owned mirror definition. The descriptor text is stored with the source, so
/// adding a mirror does not require the operator to keep the original file around.</summary>
public sealed record HytaleMirror(
    string Id,
    string Name,
    string Source,
    string DescriptorJson,
    DateTimeOffset AddedAt);

/// <summary>Persists user-added mirror definitions through the launcher's typed store. Each mirror
/// is its own entity, so adding or removing one never rewrites the instance/profile document.</summary>
public sealed class HytaleMirrors(IStore store)
{
    /// <summary>The stable kind one mirror entity lives under.</summary>
    public const string StoreKind = "hytale.mirror";

    private readonly IStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Every stored mirror, ordered by display name.</summary>
    public async Task<IReadOnlyList<HytaleMirror>> ListAsync(CancellationToken ct = default)
    {
        var mirrors = new List<HytaleMirror>();
        await foreach (var (_, mirror) in _store.QueryAsync<HytaleMirror>(ct)
            .ConfigureAwait(false))
        {
            mirrors.Add(mirror);
        }

        return [.. mirrors.OrderBy(mirror => mirror.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Finds one mirror by id or unique display name.</summary>
    public async Task<HytaleMirror> ResolveAsync(string reference, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reference);
        var matches = (await ListAsync(ct).ConfigureAwait(false))
            .Where(mirror =>
                string.Equals(mirror.Id, reference, StringComparison.Ordinal)
                || string.Equals(mirror.Name, reference, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return matches.Length switch
        {
            0 => throw new HytaleException(
                $"No Hytale mirror '{reference}'. Run: rl hytale mirror list"),
            > 1 => throw new HytaleException(
                $"Hytale mirror name '{reference}' is ambiguous; use one of: "
                + string.Join(", ", matches.Select(mirror => mirror.Id))),
            _ => matches[0],
        };
    }

    /// <summary>Adds one validated descriptor and returns the saved mirror.</summary>
    public async Task<HytaleMirror> AddAsync(
        string name,
        string source,
        string descriptorJson,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptorJson);
        var displayName = name.Trim();
        var document = await ListAsync(ct).ConfigureAwait(false);
        if (document.Any(mirror => string.Equals(
            mirror.Name, displayName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new HytaleException($"A Hytale mirror named '{displayName}' exists.");
        }

        var id = HytaleIds.Unique(
            HytaleIds.Slug(displayName),
            candidate => document.Any(mirror => string.Equals(
                mirror.Id, candidate, StringComparison.Ordinal)));
        var mirror = new HytaleMirror(id, displayName, source.Trim(), descriptorJson,
            DateTimeOffset.UtcNow);
        await _store.SetAsync(new EntityRef(StoreKind, id), mirror, ct).ConfigureAwait(false);
        return mirror;
    }

    /// <summary>Removes one mirror definition; the descriptor text goes with it.</summary>
    public async Task<HytaleMirror> RemoveAsync(
        string reference,
        CancellationToken ct = default)
    {
        var mirror = await ResolveAsync(reference, ct).ConfigureAwait(false);
        await _store.DeleteAsync<HytaleMirror>(new EntityRef(StoreKind, mirror.Id), ct)
            .ConfigureAwait(false);
        return mirror;
    }
}
